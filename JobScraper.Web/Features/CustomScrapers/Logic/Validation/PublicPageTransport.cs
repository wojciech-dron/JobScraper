using System.Net;
using System.Net.Sockets;

namespace JobScraper.Web.Features.CustomScrapers.Logic.Validation;

public record PublicPageResponse(int Status, IReadOnlyDictionary<string, string> Headers, byte[] Body);

public interface IPublicPageTransport
{
    Task<PublicPageResponse> GetAsync(Uri uri, CancellationToken ct);
}

public sealed class PublicPageTransport(IPublicAddressResolver resolver) : IPublicPageTransport
{
    public const int MaxResponseBytes = 2_000_000;

    internal async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var addresses = await resolver.ResolveAsync(context.DnsEndPoint.Host, ct);
        if (addresses.Length == 0 || addresses.Any(x => !PublicNetworkPolicy.IsPublic(x)))
            throw new PageAccessException("DNS wskazuje adres prywatny, lokalny lub zarezerwowany.");

        // Connect to the validated IP, never to the hostname: a second DNS lookup would allow rebinding.
        var socket = new Socket(addresses[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(addresses[0], context.DnsEndPoint.Port), ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task<PublicPageResponse> GetAsync(Uri uri, CancellationToken ct)
    {
        if (!PublicNetworkPolicy.TryGetUri(uri.AbsoluteUri, out _))
            throw new PageAccessException("Zablokowany adres: dozwolone są wyłącznie publiczne URL-e HTTP(S), porty 80/443, bez poświadczeń.");

        using var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            Credentials = null,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectCallback = ConnectAsync,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; JobScraperValidation/1.0)");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.Content.Headers.ContentLength > MaxResponseBytes)
            throw new PageAccessException("Zasób przekracza limit rozmiaru (2 MB).");
        if (response.Content.Headers.ContentDisposition?.DispositionType.Equals("attachment", StringComparison.OrdinalIgnoreCase) == true)
            throw new PageAccessException("Pobieranie plików jest zabronione.");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var body = new MemoryStream();
        var buffer = new byte[16_384];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (body.Length + read > MaxResponseBytes)
                throw new PageAccessException("Zasób przekracza limit rozmiaru (2 MB).");
            body.Write(buffer, 0, read);
        }

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in new[] { "Content-Type", "Location", "Content-Security-Policy" })
            if (response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values))
                headers[name] = string.Join(", ", values);
        if (headers.TryGetValue("Location", out var location))
        {
            if (!Uri.TryCreate(uri, location, out var target) || !PublicNetworkPolicy.TryGetUri(target.AbsoluteUri, out _))
                throw new PageAccessException("Przekierowanie do niedozwolonego adresu.");
            headers["Location"] = target.AbsoluteUri;
        }

        return new((int)response.StatusCode, headers, body.ToArray());
    }
}
