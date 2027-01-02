using System.Net;
using System.Net.Http;
using System.Text;
using LanMessenger.Core.Updates;
using Xunit;

namespace LanMessenger.Core.Tests;

public class UpdateTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(_respond(request));
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class FailingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new HttpRequestException("No route to host");
    }

    private static UpdateChecker Checker(StubHandler handler, string repositoryUrl = "https://github.com/TezaSoe/LanMessenger") =>
        new(new HttpClient(handler), repositoryUrl);

    [Theory]
    [InlineData("1.0.0", 1, 0, 0)]
    [InlineData("v2.1", 2, 1, 0)]
    [InlineData("0.9.12", 0, 9, 12)]
    public void Versions_parse_with_or_without_a_leading_v(string text, int major, int minor, int patch)
    {
        Assert.True(SemanticVersion.TryParse(text, out var version));
        Assert.Equal(major, version.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(patch, version.Patch);
    }

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("1.2.3.4")]
    [InlineData("1.x")]
    public void Garbage_is_not_a_version(string text) =>
        Assert.False(SemanticVersion.TryParse(text, out _));

    private sealed class SilentHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            await Task.Delay(Timeout.Infinite, ct);
            throw new InvalidOperationException("not reached");
        }
    }

    [Fact]
    public async Task An_answer_that_takes_too_long_is_explained_in_plain_words()
    {
        var checker = new UpdateChecker(new HttpClient(new SilentHandler())
        {
            Timeout = TimeSpan.FromMilliseconds(50)
        });

        var result = await checker.CheckAsync("1.0.0");

        Assert.Equal(UpdateStatus.Failed, result.Status);
        Assert.Equal("GitHub did not answer in time. Check the internet connection and try again.", result.Error);
    }

    [Fact]
    public void Comparison_is_numeric_and_prefers_the_release()
    {
        Assert.True(SemanticVersion.Parse("1.10.0") > SemanticVersion.Parse("1.9.9"));
        Assert.True(SemanticVersion.Parse("2") > SemanticVersion.Parse("1.99.99"));
        Assert.True(SemanticVersion.Parse("1.0.0") > SemanticVersion.Parse("1.0.0-rc.1"));
        Assert.Equal(0, SemanticVersion.Parse("v1.0.0").CompareTo(SemanticVersion.Parse("1.0")));
    }

    [Fact]
    public async Task A_newer_release_is_reported_with_its_page()
    {
        var handler = new StubHandler(_ => Json("""
            { "tag_name": "v1.1.0", "html_url": "https://github.com/TezaSoe/LanMessenger/releases/tag/v1.1.0",
              "draft": false, "prerelease": false }
            """));

        var result = await Checker(handler).CheckAsync("1.0.0");

        Assert.Equal(UpdateStatus.UpdateAvailable, result.Status);
        Assert.True(result.HasUpdate);
        Assert.Equal("1.1.0", result.LatestVersion);
        Assert.Equal("https://github.com/TezaSoe/LanMessenger/releases/tag/v1.1.0", result.ReleaseUrl);
        Assert.Equal("https://api.github.com/repos/TezaSoe/LanMessenger/releases/latest",
            handler.LastRequest!.RequestUri!.ToString());
        Assert.Contains("LanMessenger", handler.LastRequest.Headers.UserAgent.ToString());
    }

    [Fact]
    public async Task The_running_version_is_up_to_date()
    {
        var handler = new StubHandler(_ => Json("""
            { "tag_name": "v1.0.0", "html_url": "https://example/r", "draft": false, "prerelease": false }
            """));

        var result = await Checker(handler).CheckAsync("1.0.0");

        Assert.Equal(UpdateStatus.UpToDate, result.Status);
        Assert.False(result.HasUpdate);
    }

    [Fact]
    public async Task An_http_error_is_reported_and_never_thrown()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));

        var result = await Checker(handler).CheckAsync("1.0.0");

        Assert.Equal(UpdateStatus.Failed, result.Status);
        Assert.Contains("403", result.Error);
    }

    [Fact]
    public async Task An_offline_network_is_reported_and_never_thrown()
    {
        var checker = new UpdateChecker(new HttpClient(new FailingHandler()));

        var result = await checker.CheckAsync("1.0.0");

        Assert.Equal(UpdateStatus.Failed, result.Status);
        Assert.Contains("No route to host", result.Error);
    }

    [Fact]
    public async Task Malformed_json_is_reported_and_never_thrown()
    {
        var handler = new StubHandler(_ => Json("<>"));

        var result = await Checker(handler).CheckAsync("1.0.0");

        Assert.Equal(UpdateStatus.Failed, result.Status);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public void A_prerelease_never_offers_itself_as_an_update()
    {
        var result = UpdateChecker.ParseRelease("1.0.0",
            """{ "tag_name": "v1.2.0-beta.1", "prerelease": true }""");

        Assert.Equal(UpdateStatus.Failed, result.Status);
    }
}
