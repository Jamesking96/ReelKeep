using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReelKeep.Core;

/// <summary>
/// Keeps the download queue across restarts: unfinished (waiting / downloading) and failed jobs are written to
/// %LOCALAPPDATA%\ReelKeep\queue.json whenever the queue changes and when the app closes, and read back on start.
/// Finished jobs aren't kept - they're in the library. A download that was running when the app closed starts
/// again from the beginning.
/// </summary>
public static class QueueStore
{
    public sealed record SavedJob(
        string Url, string? VideoId, string Title, string? NamePrefix, string? NameOverride,
        SaveAs Mode, AudioFormat Format, int MaxHeight, string Folder,
        /// <summary>Library id of the item a re-download replaces (null for a new download).</summary>
        string? TargetId, bool KeepExtras,
        bool Failed, string? Detail, string? Error, bool NeedsSignIn);

    private static string FilePath => Path.Combine(AppSettings.AppDataDir, "queue.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void Save(IEnumerable<QueueJob> queue)
    {
        var jobs = queue
            .Where(j => j.State is JobState.Waiting or JobState.Working or JobState.Failed)
            .Select(j => new SavedJob(j.Url, j.VideoId, j.Title, j.NamePrefix, j.NameOverride,
                j.Options.Mode, j.Options.Format, j.Options.MaxHeight, j.Folder,
                j.Target?.Metadata.Id, j.KeepExtras,
                j.State == JobState.Failed, j.State == JobState.Failed ? j.Detail : null, j.Error, j.NeedsSignIn))
            .ToList();
        try
        {
            Directory.CreateDirectory(AppSettings.AppDataDir);
            if (jobs.Count == 0) { if (File.Exists(FilePath)) File.Delete(FilePath); return; }
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(jobs, Json));
            File.Move(tmp, FilePath, overwrite: true); // never leave a half-written file behind
        }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Saving the queue failed: " + ex.Message); }
    }

    public static List<SavedJob> Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<List<SavedJob>>(File.ReadAllText(FilePath), Json) ?? new() : new(); }
        catch (Exception ex) { System.Diagnostics.Debug.WriteLine("Reading the saved queue failed: " + ex.Message); return new(); }
    }
}
