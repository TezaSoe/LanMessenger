using System.Net;
using System.Text.Json;

namespace LanMessenger.Core.Updates;

/// <summary>Outcome of one update check; a failed check is never an exception.</summary>
public enum UpdateStatus
{
    UpToDate,
    UpdateAvailable,
    Failed
}

public sealed record UpdateCheckResult(
    UpdateStatus Status,
    string? LatestVersion = null,
    string? ReleaseUrl = null,
    string? Error = null)
{
    public bool HasUpdate => Status == UpdateStatus.UpdateAvailable;
}

/// <summary>
/// Asks GitHub for the newest published release and compares its tag with the running version.
/// Read-only: the app never downloads or installs anything, it only offers the release page.
/// </summary>
public sealed class UpdateChecker
{
    public const string DefaultRepositoryUrl = "https://github.com/TezaSoe/LanMessenger";
    public const string ApiRoot = "https://api.github.com/repos";
    public const string UserAgent = "LanMessenger";

    private readonly HttpClient _http;
    private readonly string _latestReleaseApiUrl;

    public UpdateChecker(HttpClient http, string? repositoryUrl = null)
    {
        _http = http;
        RepositoryUrl = string.IsNullOrWhiteSpace(repositoryUrl)
            ? DefaultRepositoryUrl
            : repositoryUrl.TrimEnd('/');
        _latestReleaseApiUrl = $"{ApiRoot}/{Slug(RepositoryUrl)}/releases/latest";
    }

    public string RepositoryUrl { get; }
    public string LatestReleaseUrl => $"{RepositoryUrl}/releases/latest";

    public async Task<UpdateCheckResult> CheckAsync(string currentVersion, CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, _latestReleaseApiUrl);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                return new UpdateCheckResult(UpdateStatus.Failed, Error: "No published release was found.");
            if (!response.IsSuccessStatusCode)
                return new UpdateCheckResult(UpdateStatus.Failed,
                    Error: $"GitHub answered {(int)response.StatusCode}.");
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return ParseRelease(currentVersion, body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // Not cancelled by the caller: the time limit of the HTTP client is over.
            return new UpdateCheckResult(UpdateStatus.Failed,
                Error: "GitHub did not answer in time. Check the internet connection and try again.");
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(UpdateStatus.Failed, Error: ex.Message);
        }
    }

    /// <summary>Reads GitHub's <c>releases/latest</c> JSON without any network access.</summary>
    public static UpdateCheckResult ParseRelease(string currentVersion, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                return new UpdateCheckResult(UpdateStatus.Failed, Error: "The latest release is a draft.");
            if (root.TryGetProperty("prerelease", out var prerelease) && prerelease.ValueKind == JsonValueKind.True)
                return new UpdateCheckResult(UpdateStatus.Failed, Error: "The latest release is a pre-release.");

            var tag = root.TryGetProperty("tag_name", out var tagElement) && tagElement.ValueKind == JsonValueKind.String
                ? tagElement.GetString()
                : null;
            var url = root.TryGetProperty("html_url", out var urlElement) && urlElement.ValueKind == JsonValueKind.String
                ? urlElement.GetString()
                : null;

            if (!SemanticVersion.TryParse(tag, out var latest))
                return new UpdateCheckResult(UpdateStatus.Failed,
                    Error: "The latest release has no readable version.");
            if (!SemanticVersion.TryParse(currentVersion, out var current))
                return new UpdateCheckResult(UpdateStatus.UpdateAvailable, latest.ToString(), url);

            return latest.CompareTo(current) > 0
                ? new UpdateCheckResult(UpdateStatus.UpdateAvailable, latest.ToString(), url)
                : new UpdateCheckResult(UpdateStatus.UpToDate, latest.ToString(), url);
        }
        catch (JsonException)
        {
            return new UpdateCheckResult(UpdateStatus.Failed, Error: "GitHub's answer could not be read.");
        }
    }

    /// <summary>Turns "https://github.com/owner/repo" into "owner/repo" for the API path.</summary>
    private static string Slug(string repositoryUrl)
    {
        var path = repositoryUrl;
        if (Uri.TryCreate(repositoryUrl, UriKind.Absolute, out var uri))
            path = uri.AbsolutePath;
        path = path.Trim('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
            path = path[..^4];
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length >= 2 ? $"{segments[^2]}/{segments[^1]}" : path;
    }
}
