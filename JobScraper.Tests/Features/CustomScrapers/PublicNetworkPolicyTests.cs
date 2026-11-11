using System.Net;
using JobScraper.Web.Features.CustomScrapers.Logic.Validation;
using NSubstitute;
using Shouldly;

namespace JobScraper.Tests.Features.CustomScrapers;

public class PublicNetworkPolicyTests
{
    [Theory]
    [InlineData("http://2130706433/")]
    [InlineData("http://0x7f000001/")]
    [InlineData("http://127.1/")]
    [InlineData("http://[::1]/")]
    [InlineData("http://[::ffff:127.0.0.1]/")]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    [InlineData("http://localhost./")]
    [InlineData("http://service.internal/")]
    [InlineData("http://user:secret@example.com/")]
    [InlineData("https://example.com:22/")]
    [InlineData("file:///etc/passwd")]
    [InlineData("data:text/html,hi")]
    [InlineData("ftp://example.com/")]
    [InlineData("ws://example.com/")]
    public void ShouldRejectUnsafeUrls(string url) => PublicNetworkPolicy.TryGetUri(url, out _).ShouldBeFalse();

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("10.1.2.3")]
    [InlineData("100.64.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("192.0.2.1")]
    [InlineData("198.18.0.1")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("fc00::1")]
    [InlineData("fe80::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2002:7f00:1::1")]
    [InlineData("64:ff9b::7f00:1")]
    public void ShouldRejectNonPublicAddresses(string ip) => PublicNetworkPolicy.IsPublic(IPAddress.Parse(ip)).ShouldBeFalse();

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("2606:4700:4700::1111")]
    public void ShouldAllowPublicAddresses(string ip) => PublicNetworkPolicy.IsPublic(IPAddress.Parse(ip)).ShouldBeTrue();

    [Fact]
    public async Task Transport_ShouldRejectMixedPublicAndPrivateDnsBeforeConnecting()
    {
        var resolver = Substitute.For<IPublicAddressResolver>();
        resolver.ResolveAsync("example.com", Arg.Any<CancellationToken>())
            .Returns([IPAddress.Parse("8.8.8.8"), IPAddress.Loopback]);
        var transport = new PublicPageTransport(resolver);
        var error = await Should.ThrowAsync<HttpRequestException>(() => transport.GetAsync(new Uri("https://example.com"), CancellationToken.None));
        error.InnerException.ShouldBeOfType<PageAccessException>();
        await resolver.Received(1).ResolveAsync("example.com", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Transport_ShouldResolveAndRevalidateEveryRequest()
    {
        var resolver = Substitute.For<IPublicAddressResolver>();
        resolver.ResolveAsync("example.com", Arg.Any<CancellationToken>())
            .Returns([IPAddress.Parse("10.0.0.1")], [IPAddress.Parse("169.254.169.254")]);
        var transport = new PublicPageTransport(resolver);
        for (var i = 0; i < 2; i++)
        {
            var error = await Should.ThrowAsync<HttpRequestException>(() => transport.GetAsync(new Uri("https://example.com"), CancellationToken.None));
            error.InnerException.ShouldBeOfType<PageAccessException>();
        }
        await resolver.Received(2).ResolveAsync("example.com", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Snapshot_ShouldRedactObviousSecretsAndStayBounded()
    {
        var snapshot = DomSnapshotSanitizer.Sanitize("<p>admin@example.com token=secret-value Bearer ABC123 " + new string('a', 100) + "</p>" + new string('x', 30_000));
        snapshot.ShouldNotContain("admin@example.com");
        snapshot.ShouldNotContain("secret-value");
        snapshot.ShouldNotContain("ABC123");
        snapshot.ShouldNotContain(new string('a', 100));
        snapshot.Length.ShouldBeLessThanOrEqualTo(DomSnapshotSanitizer.MaxLength);
    }
}