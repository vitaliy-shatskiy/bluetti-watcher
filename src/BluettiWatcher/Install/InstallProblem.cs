using System.ComponentModel;

namespace BluettiWatcher.Install;

/// <summary>
/// Why a setup command failed: its last error line is <c>[code] sentence</c>. The wizard tells the user its own text for the
/// code, so a code is only used where that text is true; what ends a sentence after ": " is the detail the wizard shows.
/// </summary>
internal sealed record InstallProblem(string Code, string Sentence)
{
    /// <summary>Another run holds <see cref="InstallPaths.LockFile"/>.</summary>
    public const string BusyCode = "busy";
    /// <summary>Ends with the program.</summary>
    public const string PortTakenCode = "port-taken";
    public const string DiskFullCode = "disk-full";
    /// <summary>The new version did not answer the health check, and the previous one is back.</summary>
    public const string NoAnswerCode = "no-answer";
    /// <summary>Ends with the file or the process.</summary>
    public const string FileHeldCode = "file-held";
    /// <summary>Windows refused the scheduled task.</summary>
    public const string TaskRefusedCode = "task-refused";
    /// <summary>Started from the installed bin.</summary>
    public const string InPlaceCode = "in-place";
    /// <summary>Ends with the installed version.</summary>
    public const string DowngradeCode = "downgrade";
    public const string FailedCode = "failed";

    // winerror.h
    private const int HandleDiskFull = 39, DiskIsFull = 112;

    public static InstallProblem Busy { get; } = new(BusyCode, "Another installation, update or removal of Bluetti Watcher is running");
    public static InstallProblem DiskFull { get; } = new(DiskFullCode, "There is not enough free space on the disk");
    public static InstallProblem NoAnswer { get; } = new(NoAnswerCode, "The new version did not answer, so the previous one is back");
    public static InstallProblem TaskRefused { get; } = new(TaskRefusedCode, "Windows refused the scheduled task of Bluetti Watcher");
    public static InstallProblem InPlace { get; } = new(InPlaceCode, "This is the installed program itself: start the one of the release you want to install");

    public static InstallProblem PortTaken(int port, string program) => new(PortTakenCode, $"Port {port} is used by another program: {program}");

    public static InstallProblem FileHeld(string holder) => new(FileHeldCode, $"A file of Bluetti Watcher is in use: {holder}");

    public static InstallProblem Downgrade(Version installed) => new(DowngradeCode, $"A newer version is installed already: {installed}");

    public static InstallProblem Failed(string sentence) => new(FailedCode, sentence);

    /// <summary>The problem an exception of a setup step stands for. A <see cref="Win32Exception"/> comes from the Task Scheduler.</summary>
    public static InstallProblem Of(Exception e) => e switch
    {
        InstallProblemException known => known.Problem,
        IOException when FailureText.WindowsError(e) is DiskIsFull or HandleDiskFull => DiskFull,
        Win32Exception => TaskRefused,
        _ => Failed(FailureText.Of(e)),
    };

    /// <summary>The last error line.</summary>
    public override string ToString() => $"[{Code}] {Sentence.ReplaceLineEndings(" ")}";
}
