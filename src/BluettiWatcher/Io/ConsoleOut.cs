using System.Diagnostics;
using System.Runtime.InteropServices;

namespace BluettiWatcher.Io;

/// <summary>
/// BluettiWatcher.exe is a console program and has its standard handles; its service twin BluettiWatcherService.exe (the
/// same exe with the GUI subsystem, what the logon task starts) has none: run by hand from a terminal it still prints there.
/// </summary>
internal static partial class ConsoleOut
{
    private const int AttachParentProcess = -1;

    [LibraryImport("kernel32.dll", EntryPoint = "AttachConsole")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int AttachConsole(int processId);

    [LibraryImport("kernel32.dll", EntryPoint = "GetStdHandle")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetStdHandle(int which);

    private const int StdOutput = -11, StdError = -12;

    /// <summary>A WinExe started from a terminal has no standard handle unless the caller redirected it; a redirected one is the caller's.</summary>
    private static bool HasNoHandle(int which) => GetStdHandle(which) is 0 or -1;

    /// <summary>
    /// Attaches to the parent's console and points stdout/stderr at it, for each stream the caller did not redirect
    /// (a WinExe starts with no standard handles, so attaching alone prints nothing). No parent console (the logon task,
    /// a service) = nothing happens and nothing is printed. A stream the caller redirected is written as UTF-8, as Setup and the
    /// update read it, whatever the console's code page is. Keep the result until the process ends.
    /// </summary>
    public static Attached Attach()
    {
        bool outFree = HasNoHandle(StdOutput), errFree = HasNoHandle(StdError);
        if (!outFree && !errFree) return new Attached(false, false);
        if (AttachConsole(AttachParentProcess) == 0) return new Attached(false, false);
        return new Attached(outFree, errFree);
    }

    /// <summary>Owns the writers of <see cref="Attach"/>: the attached console for stdout and/or stderr, UTF-8 for a redirected one.</summary>
    internal sealed class Attached : IDisposable
    {
        private static readonly System.Text.UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);
        private readonly StreamWriter? _console, _out, _error;

        public Attached(bool bindOut, bool bindErr)
        {
            if (bindOut || bindErr)
            {
                _console = new StreamWriter(new FileStream("CONOUT$", FileMode.Open, FileAccess.Write, FileShare.ReadWrite), Utf8) { AutoFlush = true };
                var shared = TextWriter.Synchronized(_console);
                if (bindOut) Console.SetOut(shared);
                if (bindErr) Console.SetError(shared);
            }
            if (!bindOut && Console.IsOutputRedirected)
            {
                _out = new StreamWriter(Console.OpenStandardOutput(), Utf8) { AutoFlush = true };
                Console.SetOut(_out);
            }
            if (!bindErr && Console.IsErrorRedirected)
            {
                _error = new StreamWriter(Console.OpenStandardError(), Utf8) { AutoFlush = true };
                Console.SetError(_error);
            }
        }

        public void Dispose()
        {
            _console?.Dispose();
            _out?.Dispose();
            _error?.Dispose();
        }
    }

    /// <summary>Opens <paramref name="url"/> in the default browser; a failure only says so (the address is printed anyway).</summary>
    public static void OpenBrowser(Uri url)
    {
        try { using var _ = Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Console.WriteLine($"the browser did not open ({e.GetType().Name}): open the address above by hand");
        }
    }
}
