using JobScraper.Web.Common.Entities;
using JobScraper.Web.Common.Models;
using Microsoft.Playwright;

namespace JobScraper.Web.Features.JobOffers.Scrape.Logic.Common;

public interface IPageFactory : IAsyncDisposable
{
    Task<IPage> NewPageAsync();
}

internal sealed class DefaultPageFactory : IPageFactory
{
    private static readonly string[] UserAgentStrings =
    [
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/109.0.2227.0 Safari/537.36",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/110.0.0.0 Safari/537.36",
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/109.0.3497.92 Safari/537.36",
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_0) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/110.0.0.0 Safari/537.36",
        "Mozilla/5.0 (Linux; Android 12) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/110.0.0.0 Safari/537.36",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/111.0.0.0 Safari/537.36",
    ];

    private IBrowser? _browser;
    private IPlaywright? _playwright;

    public required AppSettings AppSettings { get; set; }
    public required ScraperConfig ScrapeConfig { get; set; }
    public bool IsolatedValidation { get; init; }
    public CancellationToken ValidationCancellation { get; init; }

    public async ValueTask DisposeAsync()
    {
        _playwright?.Dispose();
        _playwright = null;

        if (_browser is not null)
        {
            await _browser.DisposeAsync();
            _browser = null;
        }
    }

    public async Task<IPage> NewPageAsync()
    {
        await DisposeAsync();

        var playwright = await Playwright.CreateAsync();
        _playwright = playwright;
        using var startupCancellation = IsolatedValidation ? ValidationCancellation.Register(playwright.Dispose) : default;
        if (IsolatedValidation)
            ValidationCancellation.ThrowIfCancellationRequested();

        if (!IsolatedValidation && AppSettings is { ContainerizedApp: false, PlaywrightMode: PlaywrightModeEnum.Local })
            Install();

        var browserType = ScrapeConfig.BrowserType switch
        {
            BrowserTypeEnum.Chromium => playwright.Chromium,
            BrowserTypeEnum.Firefox  => playwright.Firefox,
            BrowserTypeEnum.Webkit   => playwright.Webkit,
            _                        => throw new ArgumentOutOfRangeException(nameof(ScrapeConfig), ScrapeConfig.BrowserType, null),
        };

        _browser = AppSettings.PlaywrightMode switch
        {
            PlaywrightModeEnum.OverCdp => await ConnectOverCdpAsync(browserType),
            PlaywrightModeEnum.Local => await LaunchLocalBrowser(browserType),
            _ => throw new ArgumentOutOfRangeException(nameof(AppSettings), AppSettings.PlaywrightMode, null),
        };

        IPage page;
        if (IsolatedValidation)
        {
            var context = await _browser.NewContextAsync(new BrowserNewContextOptions
            {
                AcceptDownloads = false,
                ServiceWorkers = ServiceWorkerPolicy.Block,
                Offline = true,
                Proxy = new Proxy { Server = "http://127.0.0.1:9", Bypass = "<-loopback>" },
                Permissions = [],
            });
            page = await context.NewPageAsync();
        }
        else
        {
            page = await _browser.NewPageAsync(new BrowserNewPageOptions
            {
                UserAgent = UserAgentStrings[Random.Shared.Next() % UserAgentStrings.Length],
            });
        }

        page.SetDefaultTimeout(5           * 60 * 1000);
        page.SetDefaultNavigationTimeout(5 * 60 * 1000);

        return page;
    }

    private void Install()
    {
        var num = Microsoft.Playwright.Program.Main([
            "install",
            "--with-deps",
            ScrapeConfig.BrowserType.ToString().ToLower(),
        ]);

        if (num != 0)
            throw new Exception($"Playwright exited with code {num}");
    }

    private async Task<IBrowser> LaunchLocalBrowser(IBrowserType browserType)
        => await browserType.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = IsolatedValidation || !ScrapeConfig.ShowBrowserWhenScraping,
            Timeout = IsolatedValidation ? 10_000 : null,
            Args = IsolatedValidation && ScrapeConfig.BrowserType == BrowserTypeEnum.Chromium
                ? ["--force-webrtc-ip-handling-policy=disable_non_proxied_udp", "--disable-quic", "--disable-background-networking"]
                : null,
            FirefoxUserPrefs = IsolatedValidation && ScrapeConfig.BrowserType == BrowserTypeEnum.Firefox
                ? new Dictionary<string, object> { ["media.peerconnection.enabled"] = false }
                : null,
        });

    private async Task<IBrowser> ConnectOverCdpAsync(IBrowserType browserType)
    {
        if (string.IsNullOrWhiteSpace(AppSettings.CdpEndpointUrl))
            throw new ArgumentException("Playwright connection string is not set");

        return await browserType.ConnectOverCDPAsync(AppSettings.CdpEndpointUrl,
            new BrowserTypeConnectOverCDPOptions { Timeout = IsolatedValidation ? 10_000 : null });
    }
}
