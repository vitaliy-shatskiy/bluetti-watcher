using System.ComponentModel;
using System.Globalization;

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
    /// <summary>The new version did not answer the health check: the previous one is back, or a first installation is removed again.</summary>
    public const string NoAnswerCode = "no-answer";
    /// <summary>Ends with the file or the process.</summary>
    public const string FileHeldCode = "file-held";
    /// <summary>Windows refused the scheduled task.</summary>
    public const string TaskRefusedCode = "task-refused";
    /// <summary>Started from the installed bin.</summary>
    public const string InPlaceCode = "in-place";
    /// <summary>Ends with the installed version.</summary>
    public const string DowngradeCode = "downgrade";
    /// <summary>The logon task was registered with administrator rights; nothing was changed.</summary>
    public const string NeedsAdminCode = "needs-admin";
    /// <summary>Started as another account than the one signed in to this desktop; nothing was changed.</summary>
    public const string OtherUserCode = "other-user";
    /// <summary>Ended at its time limit; the next run puts right what it left.</summary>
    public const string TimedOutCode = "timed-out";
    /// <summary>Installed and running, a later step failed. Ends with what.</summary>
    public const string WarningCode = "warning";
    public const string FailedCode = "failed";

    // winerror.h
    private const int HandleDiskFull = 39, DiskIsFull = 112;

    public static InstallProblem Busy { get; } = new(BusyCode, "Another installation, update or removal of Bluetti Watcher is running");
    public static InstallProblem DiskFull { get; } = new(DiskFullCode, "There is not enough free space on the disk");
    public static InstallProblem NoAnswer { get; } = new(NoAnswerCode, "The new version did not answer, so the previous one is back");
    public static InstallProblem NoAnswerRemoved { get; } = new(NoAnswerCode, "The program did not answer, so it was removed again");
    public static InstallProblem NeedsAdmin { get; } = new(NeedsAdminCode, "The scheduled task of Bluetti Watcher was made with administrator rights. Run Setup once as administrator");
    public static InstallProblem OtherUser { get; } = new(OtherUserCode, "This runs as another account than the one signed in to Windows. Sign in to that account, or start Setup without \"Run as administrator\"");
    public static InstallProblem TaskRefused { get; } = new(TaskRefusedCode, "Windows refused the scheduled task of Bluetti Watcher");
    public static InstallProblem InPlace { get; } = new(InPlaceCode, "This is the installed program itself: start the one of the release you want to install");

    public static InstallProblem PortTaken(int port, string program) => new(PortTakenCode, $"Port {port} is used by another program: {program}");

    public static InstallProblem FileHeld(string holder) => new(FileHeldCode, $"A file of Bluetti Watcher is in use: {holder}");

    public static InstallProblem Downgrade(Version installed) => new(DowngradeCode, $"A newer version is installed already: {installed}");

    public static InstallProblem TimedOut(TimeSpan limit) => new(TimedOutCode, string.Create(CultureInfo.InvariantCulture, $"It did not end within {limit.TotalMinutes} minutes and was stopped. The next run puts right what it left"));

    /// <summary>The wizard shows what follows the last ": " of a sentence, so the detail itself holds none.</summary>
    public static InstallProblem Warning(string what)
    {
        ArgumentNullException.ThrowIfNull(what);
        return new(WarningCode, $"Bluetti Watcher is installed and runs, but a later step failed: {what.Replace(": ", " - ", StringComparison.Ordinal)}");
    }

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
