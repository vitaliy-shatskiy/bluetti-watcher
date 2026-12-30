using System.Text.Json;
using BluettiWatcher.Io;

namespace BluettiWatcher.Update;

/// <summary><c>update-state.json</c> in the data directory, written by the service only.</summary>
internal static class UpdateStateFile
{
    public const string FileName = "update-state.json";

    public static string PathOf(string dataDir) => Path.Combine(dataDir, FileName);

    /// <summary>
    /// The saved state; an empty one (the switch off) when there is none or it does not parse, the bad file kept as
    /// <c>.bad</c>. Null when the file is there and cannot be read or set aside now: what it holds is not known, so nothing
    /// is asked, installed or written over it, and the next pass reads it again.
    /// </summary>
    public static UpdateState? Load(string dataDir, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(log);
        string path = PathOf(dataDir);
        try
        {
            if (Parse(File.ReadAllText(path)) is { } state) return state;
            File.Move(path, path + ".bad", overwrite: true);
            log($"UPDATE - {FileName} does not parse: kept as {FileName}.bad, the automatic update is off");
            return new UpdateState();
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new UpdateState(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log($"UPDATE - {FileName} cannot be read ({e.GetType().Name}): no update until it can");
            return null;
        }
    }

    /// <summary>False when the state could not be written: the request or the installation it was to record must not start.</summary>
    public static bool TrySave(string dataDir, UpdateState state, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(log);
        try
        {
            AtomicJsonFile.Write(PathOf(dataDir), w => JsonSerializer.Serialize(w, state, UpdateJson.Default.UpdateState));
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log($"UPDATE - {FileName} cannot be written ({e.GetType().Name}): nothing is asked or installed");
            return false;
        }
    }

    private static UpdateState? Parse(string text)
    {
        try { return JsonSerializer.Deserialize(text, UpdateJson.Default.UpdateState); }
        catch (JsonException) { return null; }
    }
}
