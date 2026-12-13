using System;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace BlankCast.App.Services;

public sealed record UpdateInfo(string TagName, string ReleaseUrl);

public static class UpdateCheckService
{
    public const string CurrentVersion = "1.1.0";
    private const string LatestReleaseApiUrl = "https://api.github.com/repos/AqibMiah000/BlankCast/releases/latest";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"BlankCast/{CurrentVersion}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static bool IsNewerVersion(string? latestTag, string? currentVersion = null)
    {
        if (!TryParseSemVer(latestTag, out var latest)) return false;
        if (!TryParseSemVer(currentVersion ?? CurrentVersion, out var current)) return false;
        return latest > current;
    }

    private static bool TryParseSemVer(string? raw, out Version parsed)
    {
        parsed = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(raw)) return false;

        string s = raw.Trim();
        if (s.StartsWith('v') || s.StartsWith('V'))
        {
            s = s[1..];
        }

        int dash = s.IndexOfAny(['-', '+']);
        if (dash > 0)
        {
            s = s[..dash];
        }

        string[] parts = s.Split('.');
        if (parts.Length < 2 || parts.Length > 4) return false;
        if (!int.TryParse(parts[0], out int major) || major < 0) return false;
        if (!int.TryParse(parts[1], out int minor) || minor < 0) return false;
        int patch = 0;
        if (parts.Length >= 3 && (!int.TryParse(parts[2], out patch) || patch < 0)) return false;

        parsed = new Version(major, minor, patch);
        return true;
    }

    public static async Task<UpdateInfo?> CheckForUpdateAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await Http.GetAsync(LatestReleaseApiUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;

            string json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (root.TryGetProperty("draft", out var draftProp) && draftProp.GetBoolean()) return null;
            if (root.TryGetProperty("prerelease", out var preProp) && preProp.GetBoolean()) return null;

            string tag = root.TryGetProperty("tag_name", out var tagProp) ? (tagProp.GetString() ?? string.Empty) : string.Empty;
            string url = root.TryGetProperty("html_url", out var urlProp) ? (urlProp.GetString() ?? string.Empty) : string.Empty;

            if (string.IsNullOrWhiteSpace(tag) || string.IsNullOrWhiteSpace(url)) return null;
            return IsNewerVersion(tag, CurrentVersion) ? new UpdateInfo(tag, url) : null;
        }
        catch
        {
            return null;
        }
    }
}
