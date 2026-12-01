using System.Collections.Concurrent;
using Microsoft.Playwright;

namespace JobScraper.Web.Features.CustomScrapers.Logic.Validation;

internal sealed class IsolatedScriptPage(IPage page, IPublicPageTransport transport, CancellationToken ct, int maxRequests = 100)
{
    private const int MaxRedirects = 10;
    private const string Policy = "default-src http: https:; script-src http: https: 'unsafe-inline' 'unsafe-eval'; " +
        "style-src http: https: 'unsafe-inline'; connect-src http: https:; worker-src 'none'; frame-src 'none'; " +
        "object-src 'none'; form-action 'none'; base-uri 'none'; sandbox allow-scripts allow-same-origin";

    private readonly ConcurrentQueue<string> _errors = new();
    private int requestCount;
    private long responseBytes;

    public IReadOnlyList<string> Errors => _errors.Distinct().Take(20).ToArray();

    public async Task InitializeAsync()
    {
        page.SetDefaultTimeout(10_000);
        page.SetDefaultNavigationTimeout(15_000);
        page.Context.Page += (_, popup) => { _errors.Enqueue("Otwarcie dodatkowej strony jest zabronione."); _ = popup.CloseAsync(); };
        page.Download += (_, download) => { _errors.Enqueue("Pobieranie plików jest zabronione."); _ = download.CancelAsync(); };
        page.FrameNavigated += (_, frame) =>
        {
            if (frame == page.MainFrame && !frame.Url.StartsWith("chrome-error://", StringComparison.OrdinalIgnoreCase) &&
                !IsPublicNavigation(frame.Url))
                _errors.Enqueue("Nawigacja do adresu innego niż publiczny HTTP(S) jest zabroniona.");
        };
        await page.Context.RouteWebSocketAsync("**/*", async socket =>
        {
            _errors.Enqueue("Kanały WebSocket są zabronione.");
            await socket.CloseAsync();
        });
        await page.Context.AddInitScriptAsync("""
            (() => {
                for (const name of ['WebSocket','WebTransport','RTCPeerConnection','webkitRTCPeerConnection',
                    'Worker','SharedWorker']) {
                    Object.defineProperty(globalThis, name, { value: undefined, writable: false, configurable: false });
                }
                Object.defineProperty(globalThis, 'open', { value: () => null, writable: false, configurable: false });
            })();
            """);
        await page.Context.RouteAsync("**/*", HandleRouteAsync);
    }

    private async Task HandleRouteAsync(IRoute route)
    {
        var request = route.Request;
        var isMainFrameNavigation = request.IsNavigationRequest && request.Frame == page.MainFrame;
        try
        {
            ct.ThrowIfCancellationRequested();
            if (Interlocked.Increment(ref requestCount) > maxRequests)
                throw new PageAccessException($"Przekroczono limit {maxRequests} żądań w teście.");
            if (request.IsNavigationRequest && request.Frame != page.MainFrame)
            {
                await route.AbortAsync();
                return;
            }
            if (request.Method != "GET" || !PublicNetworkPolicy.TryGetUri(request.Url, out var uri))
                throw new PageAccessException("Zablokowano żądanie: dozwolony jest tylko GET do publicznego URL HTTP(S).");
            if (request.ResourceType is "websocket" or "manifest")
                throw new PageAccessException("Dodatkowe ramki i kanały komunikacji są zabronione.");

            var response = await GetResponseAsync(uri);
            if (response.Body.Length > PublicPageTransport.MaxResponseBytes ||
                Interlocked.Add(ref responseBytes, response.Body.Length) > maxRequests * 80_000L)
                throw new PageAccessException("Przekroczono limit rozmiaru zasobów testu.");
            if (request.IsNavigationRequest && response.Status >= 400)
                throw new PageAccessException($"Strona niedostępna: HTTP {response.Status} (możliwa blokada dostępu).");
            var headers = new Dictionary<string, string>(response.Headers, StringComparer.OrdinalIgnoreCase);
            // A second CSP adds restrictions without removing the site's own policy.
            headers["Content-Security-Policy"] = headers.TryGetValue("Content-Security-Policy", out var existing)
                ? existing + ", " + Policy : Policy;
            if (headers.TryGetValue("Location", out var location) &&
                (!Uri.TryCreate(uri, location, out var target) || !PublicNetworkPolicy.TryGetUri(target.AbsoluteUri, out _)))
                throw new PageAccessException("Przekierowanie do niedozwolonego adresu.");
            await route.FulfillAsync(new RouteFulfillOptions { Status = response.Status, Headers = headers, BodyBytes = response.Body });
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested && (isMainFrameNavigation || ex is PageAccessException))
                _errors.Enqueue(ex is PageAccessException
                    ? ex.Message
                    : $"Nie udało się pobrać zasobu w izolowanym teście ({ex.GetType().Name}): {Detail(ex)}");
            try { await route.AbortAsync(); }
            catch (PlaywrightException) { }
        }
    }

    private async Task<PublicPageResponse> GetResponseAsync(Uri uri)
    {
        for (var redirectCount = 0;; redirectCount++)
        {
            var response = await transport.GetAsync(uri, ct);
            if (!IsRedirect(response.Status) || !response.Headers.TryGetValue("Location", out var location))
                return response;
            if (redirectCount >= MaxRedirects)
                throw new PageAccessException($"Przekroczono limit {MaxRedirects} przekierowań.");
            if (!Uri.TryCreate(uri, location, out var target) ||
                !PublicNetworkPolicy.TryGetUri(target.AbsoluteUri, out uri))
                throw new PageAccessException("Przekierowanie do niedozwolonego adresu.");
        }
    }

    private static bool IsRedirect(int status) => status is >= 300 and <= 303 or 307 or 308;

    public async Task NavigateAsync(string url)
    {
        if (!PublicNetworkPolicy.TryGetUri(url, out _))
            throw new PageAccessException("Wymagany publiczny URL HTTP(S), port 80/443, bez poświadczeń.");
        try
        {
            await page.GotoAsync(url, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
            await page.WaitForTimeoutAsync(250);
            if (!PublicNetworkPolicy.TryGetUri(page.Url, out _))
                throw new PageAccessException("Strona przekierowała do niedozwolonego adresu.");
            var accessBlocked = await page.EvaluateAsync<bool>("""
                () => !!document.querySelector('[data-sitekey], iframe[src*="captcha"], #challenge-running, #cf-challenge-running') ||
                    /captcha|access denied|verify you are human|just a moment|checking your browser|attention required/i.test(document.title) ||
                    /access denied|verify you are human|checking your browser|potwierdź, że jesteś człowiekiem/i.test((document.body?.innerText || '').slice(0, 4000))
                """);
            if (accessBlocked)
                throw new PageAccessException("Strona wymaga CAPTCHA lub blokuje automatyczny dostęp.");
        }
        catch (PlaywrightException ex)
        {
            throw new PageAccessException(
                $"Nie udało się otworzyć strony w izolowanej sesji (sieć, przekierowanie lub blokada dostępu): {Detail(ex)}");
        }
    }

    private static string Detail(Exception ex)
    {
        var detail = DomSnapshotSanitizer.Sanitize(ex.Message);
        return detail[..Math.Min(detail.Length, 1200)];
    }

    private static bool IsPublicNavigation(string url) => PublicNetworkPolicy.TryGetUri(url, out _);
}
