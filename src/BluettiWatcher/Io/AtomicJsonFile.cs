using System.Text.Json;

namespace BluettiWatcher.Io;

/// <summary>A small JSON file written whole or not at all: a temp file beside it, flushed to disk, then a replace.</summary>
internal static class AtomicJsonFile
{
    /// <summary>Writes what <paramref name="body"/> puts into the writer to <paramref name="path"/>, creating its directory. Throws IOException / UnauthorizedAccessException.</summary>
    public static void Write(string path, Action<Utf8JsonWriter> body)
    {
        ArgumentNullException.ThrowIfNull(body);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);   // a full path always has a directory
        string tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using (var w = new Utf8JsonWriter(fs)) body(w);
            fs.Flush(flushToDisk: true);
        }
        File.Move(tmp, path, overwrite: true);
    }
}
