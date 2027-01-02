using BluettiWatcher.Install;

namespace BluettiWatcher.Tests.Install;

/// <summary>The real file operations, each told first ("move bin.new bin"): a test records it, refuses it or stops there.</summary>
internal sealed class HookedFiles(Action<string> before) : IInstallFiles
{
    private readonly InstallFiles _real = new();

    public void MoveFolder(string from, string to) => Do($"move {Name(from)} {Name(to)}", () => _real.MoveFolder(from, to));

    public void DeleteFolder(string path) => Do($"delete {Name(path)}", () => _real.DeleteFolder(path));

    public void DeleteFile(string path) => Do($"delete {Name(path)}", () => _real.DeleteFile(path));

    public void CopyFolder(string from, string to) => Do($"copy {Name(from)} {Name(to)}", () => _real.CopyFolder(from, to));

    public void CopyFile(string from, string to) => Do($"write {Name(to)}", () => _real.CopyFile(from, to));

    public void WriteFile(string path, byte[] content) => Do($"write {Name(path)}", () => _real.WriteFile(path, content));

    public IReadOnlyList<string> Flush(string folder)
    {
        before($"flush {Name(folder)}");
        return _real.Flush(folder);
    }

    private void Do(string step, Action change)
    {
        before(step);
        change();
    }

    private static string Name(string path) => Path.GetFileName(path);
}
