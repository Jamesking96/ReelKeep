using System.Net;
using System.Text.RegularExpressions;

namespace ReelKeep.Core;

/// <summary>
/// Site-independent helpers for links and the data yt-dlp returns. ReelKeep has no per-site rules: whether a link
/// is one video, a playlist, or a video inside a playlist is decided by asking yt-dlp (see
/// <see cref="YtDlpService.ProbeAsync"/>), so every site yt-dlp supports works the same way.
/// </summary>
public static class Links
{
    /// <summary>
    /// The id ReelKeep uses for the library. A site's own id is kept as-is unless it's a plain number, which many
    /// sites use and which could clash between them - those get the extractor's name in front ("&lt;extractor&gt;-123456").
    /// </summary>
    public static string LibraryKey(string? extractorKey, string rawId)
    {
        if (string.IsNullOrEmpty(rawId) || string.IsNullOrEmpty(extractorKey) || !rawId.All(char.IsAsciiDigit)) return rawId;
        var prefix = Regex.Replace(extractorKey.Split(':')[0].ToLowerInvariant(), "[^a-z0-9]", "");
        return prefix.Length == 0 ? rawId : prefix + "-" + rawId;
    }

    /// <summary>yt-dlp sometimes hands back HTML-escaped titles and links ("&amp;#039;", "&amp;amp;").</summary>
    public static string? Clean(string? s) => s == null ? null : WebUtility.HtmlDecode(s).Trim();

    /// <summary>A link's host for display ("example.com"), or "the site".</summary>
    public static string HostName(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? Regex.Replace(u.Host, @"^(www|m)\.", "", RegexOptions.IgnoreCase) : "the site";
}
