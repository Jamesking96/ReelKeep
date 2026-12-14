using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ReelKeep.Core;

/// <summary>
/// Looks up community-submitted "skip" segments (in-video sponsor reads, self-promotion, "like &amp; subscribe"
/// reminders, intros/outros) from the public SponsorBlock API: https://wiki.sponsor.ajay.app/w/API_Docs
/// The player then seeks past them automatically.
///
/// Privacy: the lookup uses the API's hash-prefix form - only the first 4 characters of the SHA-256 of the video id
/// are sent, and the matching video is picked out of the answer locally. So any library item can be checked
/// without revealing which video it is; items the service has no data for simply get no segments.
/// </summary>
public static class SponsorBlockService
{
    public static readonly string[] Categories = { "sponsor", "selfpromo", "interaction", "intro", "outro", "preview", "music_offtopic" };

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task<List<SponsorSegment>> GetSegmentsAsync(string videoId, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(videoId)) return new();
        var prefix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(videoId)))[..4].ToLowerInvariant();
        var cats = Uri.EscapeDataString(JsonSerializer.Serialize(Categories));
        using var resp = await Http.GetAsync($"https://sponsor.ajay.app/api/skipSegments/{prefix}?categories={cats}", ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return new(); // nothing submitted for any video with that prefix
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var list = new List<SponsorSegment>();
        foreach (var video in doc.RootElement.EnumerateArray())
        {
            if (!video.TryGetProperty("videoID", out var id) || id.GetString() != videoId) continue;
            if (!video.TryGetProperty("segments", out var segments)) continue;
            foreach (var s in segments.EnumerateArray())
            {
                if (s.TryGetProperty("actionType", out var at) && at.GetString() != "skip") continue;
                var seg = s.GetProperty("segment");
                list.Add(new SponsorSegment(seg[0].GetDouble(), seg[1].GetDouble(),
                    s.GetProperty("category").GetString() ?? "", s.GetProperty("UUID").GetString() ?? ""));
            }
        }
        return list.OrderBy(x => x.Start).ToList();
    }
}
