using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace ReelKeep.Core;

public sealed record DownloadProgress(double Percent, string Speed, string Eta, string FormatId);

public sealed record DownloadResult(string VideoFile, string? AudioFile);

/// <summary>
/// One video in a playlist/channel listing (from yt-dlp --flat-playlist, so no per-video request).
/// <see cref="Id"/> is the library key, or "" when the site's listing doesn't give ids; <see cref="Title"/> may be ""
/// when the listing doesn't give titles either.
/// </summary>
public sealed record PlaylistItem(int Index, string Id, string Title, string Url, double? Duration, string? Channel, bool Unavailable);

public sealed record PlaylistInfo(string Title, string? Channel, string SourceUrl, List<PlaylistItem> Items);

/// <summary>What a link is: one video (<see cref="Video"/>, plus whether it also belongs to a playlist) or a list.</summary>
public sealed record ProbeResult(VideoMetadata? Video, string? RawJson, PlaylistInfo? Playlist, bool InPlaylist);

/// <summary>
/// Thin wrapper around the yt-dlp command-line tool (https://github.com/yt-dlp/yt-dlp).
/// yt-dlp does the hard part (each site's formats, signatures and frequent changes) and is updated often,
/// which makes it far more reliable than re-implementing any site's protocol in C#. ReelKeep has no per-site code:
/// anything yt-dlp supports works.
///
/// - yt-dlp.exe is looked up in the app's tools folder, then PATH, and downloaded on first run if missing.
/// - ffmpeg is optional. With it, video+audio are merged into one .mp4. Without it, the best video-only
///   and audio-only streams are saved separately and VLC plays them together (audio as an "input slave").
/// - Some sites need a JavaScript runtime for full format access; deno is used automatically if present,
///   otherwise Node.js is enabled via --js-runtimes.
/// </summary>
public sealed class YtDlpService
{
    private const string YtDlpDownloadUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";

    public string ToolsDir { get; } = Path.Combine(AppSettings.AppDataDir, "tools");
    public string? YtDlpPath { get; private set; }
    public string? FfmpegPath { get; private set; }

    /// <summary>Point yt-dlp at an ffmpeg (e.g. one the app just downloaded).</summary>
    public void SetFfmpeg(string? path) { if (path != null) FfmpegPath = path; }
    public string? JsRuntime { get; private set; }
    public string? Version { get; private set; }

    public bool HasFfmpeg => FfmpegPath != null;

    public async Task EnsureReadyAsync(IProgress<string> status, CancellationToken ct = default)
    {
        Directory.CreateDirectory(ToolsDir);

        YtDlpPath = FirstExisting(Path.Combine(ToolsDir, "yt-dlp.exe"), Path.Combine(AppContext.BaseDirectory, "yt-dlp.exe"))
                    ?? FindOnPath("yt-dlp.exe");
        if (YtDlpPath == null)
        {
            status.Report("Downloading yt-dlp.exe (first run only)...");
            var target = Path.Combine(ToolsDir, "yt-dlp.exe");
            using var http = new HttpClient();
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ReelKeep/1.0");
            await using (var src = await http.GetStreamAsync(YtDlpDownloadUrl, ct))
            await using (var dst = File.Create(target + ".tmp"))
                await src.CopyToAsync(dst, ct);
            File.Move(target + ".tmp", target, overwrite: true);
            YtDlpPath = target;
        }

        FfmpegPath = FirstExisting(Path.Combine(ToolsDir, "ffmpeg.exe"), Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"))
                     ?? FindOnPath("ffmpeg.exe");

        // deno is yt-dlp's default JS runtime; fall back to node if that's what is installed.
        if (FindOnPath("deno.exe") != null) JsRuntime = "deno";
        else if (FindOnPath("node.exe") != null) JsRuntime = "node";
        else JsRuntime = null;

        var (_, stdout, _) = await RunAsync(new[] { "--version" }, null, ct);
        Version = stdout.Trim();
        status.Report("Ready");
    }

    /// <summary>Update yt-dlp itself (do this when a site change breaks downloads).</summary>
    public async Task<string> UpdateAsync(CancellationToken ct = default)
    {
        var (_, o, e) = await RunAsync(new[] { "-U" }, null, ct);
        var (_, v, _) = await RunAsync(new[] { "--version" }, null, ct);
        Version = v.Trim();
        return (o + e).Trim();
    }

    /// <summary>
    /// What a link is, in one yt-dlp call that works the same for every site: a single video (with its full
    /// metadata), a playlist / channel / user page (listed flat, so it's quick), or a video that also belongs to
    /// a playlist. The last is spotted from yt-dlp's own message "Downloading just the video … because of
    /// --no-playlist", which every extractor that understands playlist links prints.
    /// </summary>
    public async Task<ProbeResult> ProbeAsync(string url, CancellationToken ct = default)
    {
        // --no-quiet: yt-dlp's progress messages are printed too (before the JSON, which is the last line)
        var args = CommonArgs().Concat(new[] { "-J", "--no-playlist", "--flat-playlist", "--skip-download", "--no-quiet", url });
        var (code, stdout, stderr) = await RunAsync(args, null, ct);
        var json = stdout.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith('{'));
        if (code != 0 || json == null)
            throw new InvalidOperationException("yt-dlp could not read this link:\n" + LastErrors(stderr));

        string? type;
        using (var doc = System.Text.Json.JsonDocument.Parse(json))
            type = doc.RootElement.TryGetProperty("_type", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.String ? t.GetString() : null;
        if (type is "playlist" or "multi_video")
            return new ProbeResult(null, null, await ParsePlaylistAsync(json, url, 0, ct), false);

        var inList = stdout.Contains("because of --no-playlist", StringComparison.OrdinalIgnoreCase);
        return new ProbeResult(VideoMetadata.FromYtDlpJson(json), json, null, inList);
    }

    /// <summary>
    /// List the videos in a playlist (or channel / user page) without downloading anything. Uses --flat-playlist,
    /// so a 500-video playlist is one quick request instead of 500. A video link that belongs to a playlist lists
    /// that playlist. Some sites leave titles out of a flat listing - see <see cref="LookupTitlesAsync"/>.
    /// </summary>
    public async Task<PlaylistInfo> GetPlaylistAsync(string url, CancellationToken ct = default)
    {
        var (code, stdout, stderr) = await RunAsync(CommonArgs().Concat(new[] { "--flat-playlist", "--yes-playlist", "-J", url }), null, ct);
        if (code != 0 || string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException("yt-dlp could not read this playlist:\n" + LastErrors(stderr));
        return await ParsePlaylistAsync(stdout, url, 0, ct);
    }

    /// <summary>Extractor names of entries that are lists themselves (a channel's tabs, a user's playlists...).</summary>
    private static readonly Regex ListLikeExtractor = new("(Tab|Playlist|List|Album|Channel|User|Group|Collection|Showcase|Feed|Search)$", RegexOptions.IgnoreCase);

    private async Task<PlaylistInfo> ParsePlaylistAsync(string json, string url, int depth, CancellationToken ct)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var r = doc.RootElement;
        string? Str(System.Text.Json.JsonElement e, string n) =>
            e.TryGetProperty(n, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
        static bool IsHttp(string? u) => u != null && (u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || u.StartsWith("https://", StringComparison.OrdinalIgnoreCase));

        if (Str(r, "_type") is not ("playlist" or "multi_video"))
            throw new InvalidOperationException("That link is a single video, not a playlist.");

        var listExtractor = Str(r, "extractor_key");
        var items = new List<PlaylistItem>();
        var nestedLists = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (r.TryGetProperty("entries", out var entries) && entries.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var e in entries.EnumerateArray())
            {
                var entryUrl = Links.Clean(Str(e, "url"));
                var videoUrl = IsHttp(entryUrl) ? entryUrl : Links.Clean(Str(e, "webpage_url")) is { } w && IsHttp(w) ? w : null;
                var ie = Str(e, "ie_key") ?? listExtractor;
                // Channel / user pages can list their tabs or playlists rather than videos
                if (Str(e, "_type") is "playlist" || (Str(e, "ie_key") is { } k && ListLikeExtractor.IsMatch(k)))
                {
                    if (videoUrl != null) nestedLists.Add(videoUrl);
                    continue;
                }
                if (videoUrl == null || !seen.Add(videoUrl)) continue;

                var rawId = Str(e, "id");
                var title = Links.Clean(Str(e, "title"));
                var availability = Str(e, "availability");
                var unavailable = title is "[Private video]" or "[Deleted video]" ||
                                  availability is "private" or "needs_auth" or "subscriber_only" or "premium_only";
                double? dur = e.TryGetProperty("duration", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.Number ? d.GetDouble() : null;
                items.Add(new PlaylistItem(items.Count + 1, rawId == null ? "" : Links.LibraryKey(ie, rawId), title ?? "", videoUrl, dur,
                    Links.Clean(Str(e, "channel") ?? Str(e, "uploader")), unavailable));
            }
        }

        var listTitle = Links.Clean(Str(r, "title"));
        var listChannel = Links.Clean(Str(r, "channel") ?? Str(r, "uploader"));

        // A page that only lists other lists (e.g. a channel's "Videos" tab): open the first one
        if (items.Count == 0 && nestedLists.Count > 0 && depth == 0)
        {
            var (code, stdout, stderr) = await RunAsync(CommonArgs().Concat(new[] { "--flat-playlist", "--yes-playlist", "-J", nestedLists[0] }), null, ct);
            if (code == 0 && !string.IsNullOrWhiteSpace(stdout))
            {
                var inner = await ParsePlaylistAsync(stdout, nestedLists[0], depth + 1, ct);
                return inner with { Title = listTitle ?? inner.Title, Channel = listChannel ?? inner.Channel, SourceUrl = url };
            }
        }
        if (items.Count == 0) throw new InvalidOperationException("That link didn't contain any downloadable videos.");

        listTitle ??= Links.Clean(Str(r, "id")) is { } lid ? $"{Links.HostName(url)} · {lid}" : Links.HostName(url) + " playlist";
        return new PlaylistInfo(listTitle, listChannel, url, items);
    }

    /// <summary>One video's title / length found by <see cref="LookupTitlesAsync"/>, keyed by the link that was looked up.</summary>
    public sealed record TitleInfo(string Url, string? Title, double? Duration, string? Channel);

    /// <summary>
    /// Fetch titles and lengths for videos a flat listing left unnamed. Four yt-dlp processes share the links, and
    /// each result is reported as soon as it's printed, so the list fills in while the user looks at it.
    /// </summary>
    public async Task LookupTitlesAsync(IReadOnlyList<string> urls, IProgress<TitleInfo> found, CancellationToken ct)
    {
        const int lanes = 4;
        var batches = urls.Select((u, i) => (u, i)).GroupBy(x => x.i % lanes).Select(g => g.Select(x => x.u).ToList()).ToList();
        await Task.WhenAll(batches.Select(b => RunAsync(CommonArgs().Concat(new[]
        {
            "--skip-download", "--ignore-errors", "--no-playlist",
            "--print", "%(original_url)s\t%(duration|)s\t%(uploader|)s\t%(title)s",
        }).Concat(b), line =>
        {
            var p = line.Split('\t');
            if (p.Length < 4 || !p[0].StartsWith("http", StringComparison.OrdinalIgnoreCase)) return;
            found.Report(new TitleInfo(p[0], Links.Clean(string.Join('\t', p[3..])),
                double.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var dd) ? dd : null,
                p[2].Length > 0 ? Links.Clean(p[2]) : null));
        }, ct)));
    }

    /// <summary>
    /// Download into <paramref name="outDir"/> using the temporary base name <paramref name="tempBase"/>
    /// (the caller renames the result to the user's chosen name afterwards).
    /// </summary>
    /// <param name="audioOnly">Only fetch the best audio stream (for MP3/FLAC/M4A/WAV export).</param>
    /// <param name="preferAac">Prefer the site's AAC (m4a) audio when it has one - lets an M4A export be a lossless copy.</param>
    public async Task<DownloadResult> DownloadAsync(string url, VideoMetadata meta, string outDir, string tempBase,
        bool audioOnly, bool preferAac, int maxHeight,
        IProgress<DownloadProgress> progress, IProgress<string> log, CancellationToken ct = default)
    {
        Directory.CreateDirectory(outDir);
        var h = maxHeight > 0 ? $"[height<={maxHeight}]" : "";

        var args = CommonArgs().ToList();
        args.AddRange(new[]
        {
            "--no-playlist", "--newline", "--progress", "--windows-filenames", "--no-mtime",
            "--progress-template", "download:[dl]%(progress._percent_str)s|%(progress._speed_str)s|%(progress._eta_str)s|%(info.format_id)s",
            // Print the final path of every file once post-processing is done
            "--print", "after_move:filepath",
        });

        if (audioOnly)
        {
            // Best audio only. Opus (usually best quality) unless AAC is wanted for a lossless M4A copy.
            args.AddRange(new[]
            {
                "-f", preferAac ? "ba[ext=m4a]/ba/b" : "ba/b",
                "-o", Path.Combine(outDir, tempBase + ".%(ext)s"),
            });
        }
        else if (HasFfmpeg)
        {
            // Sort: resolution first, then prefer H.264 + AAC so the .mp4 plays in any player, not just VLC.
            args.AddRange(new[]
            {
                "--ffmpeg-location", FfmpegPath!,
                "-f", $"bv*{h}+ba/b{h}/b",
                "-S", maxHeight > 0 ? $"res:{maxHeight},vcodec:h264,acodec:m4a" : "res,vcodec:h264,acodec:m4a",
                "--merge-output-format", "mp4",
                "-o", Path.Combine(outDir, tempBase + ".%(ext)s"),
            });
        }
        else
        {
            // No ffmpeg: grab video-only and audio-only as two files ("," = download both formats).
            args.AddRange(new[]
            {
                "-f", $"bv{h},ba/b",
                "-o", Path.Combine(outDir, tempBase + ".f%(format_id)s.%(ext)s"),
            });
        }
        args.Add(url);

        var files = new List<string>();
        var (code, _, stderr) = await RunAsync(args, line =>
        {
            if (line.StartsWith("[dl]"))
            {
                var p = line[4..].Split('|');
                if (p.Length >= 4 && double.TryParse(p[0].Trim().TrimEnd('%'), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var pct))
                    progress.Report(new DownloadProgress(pct, p[1].Trim(), p[2].Trim(), p[3].Trim()));
            }
            else if (File.Exists(line.Trim()))
            {
                files.Add(line.Trim());
            }
            else if (!string.IsNullOrWhiteSpace(line))
            {
                log.Report(line);
            }
        }, ct);

        if (code != 0 || files.Count == 0)
        {
            // Fallback: look for anything named after the id (e.g. when --print output was swallowed)
            files = Directory.EnumerateFiles(outDir, tempBase + ".*")
                .Where(f => !f.EndsWith(".json") && !f.EndsWith(".jpg") && !f.EndsWith(".part") && !f.EndsWith(".ytdl"))
                .ToList();
            if (code != 0 || files.Count == 0)
                throw new InvalidOperationException("Download failed:\n" + LastErrors(stderr));
        }

        if (files.Count == 1) return new DownloadResult(files[0], null);

        // Two DASH files: work out which is video and which is audio from the format id in the name.
        string? video = null, audio = null;
        foreach (var f in files)
        {
            var m = Regex.Match(Path.GetFileName(f), @"\.f([^.]+)\.[^.]+$");
            var isVideo = m.Success && meta.FormatHasVideo.TryGetValue(m.Groups[1].Value, out var hv) ? hv : f.EndsWith(".mp4");
            if (isVideo) video ??= f; else audio ??= f;
        }
        return new DownloadResult(video ?? files[0], audio);
    }

    /// <summary>
    /// Sign-in for videos that need an account (e.g. age-restricted ones): either
    /// <c>--cookies-from-browser firefox</c> or <c>--cookies C:\path\cookies.txt</c>. Empty = not signed in.
    /// </summary>
    public IReadOnlyList<string> AuthArgs { get; set; } = Array.Empty<string>();

    private IEnumerable<string> CommonArgs()
    {
        if (JsRuntime == "node") { yield return "--js-runtimes"; yield return "node"; }
        yield return "--no-warnings";
        // UTF-8 output on Windows too (otherwise --print text such as titles comes out in the system code page)
        yield return "--encoding"; yield return "utf-8";
        foreach (var a in AuthArgs) yield return a;
    }

    /// <summary>Run yt-dlp, streaming stdout lines to <paramref name="onLine"/>. Kills the process tree on cancel.</summary>
    private async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(IEnumerable<string> args, Action<string>? onLine, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(YtDlpPath ?? throw new InvalidOperationException("yt-dlp not initialised"))
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";

        using var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data == null) return; lock (stdout) stdout.AppendLine(e.Data); onLine?.Invoke(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data == null) return; lock (stderr) stderr.AppendLine(e.Data); };

        p.Start();
        using var killOnCancel = ct.Register(() => { try { p.Kill(entireProcessTree: true); } catch { /* already gone */ } });
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw;
        }
        p.WaitForExit(); // flush async readers
        return (p.ExitCode, stdout.ToString(), stderr.ToString());
    }

    private static string LastErrors(string stderr)
    {
        var lines = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var errors = lines.Where(l => l.StartsWith("ERROR")).ToList();
        return string.Join("\n", (errors.Count > 0 ? errors : lines.TakeLast(5)));
    }

    private static string? FirstExisting(params string[] paths) => paths.FirstOrDefault(File.Exists);

    private static string? FindOnPath(string exe)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(full)) return full;
            }
            catch { /* bad PATH entry */ }
        }
        return null;
    }
}
