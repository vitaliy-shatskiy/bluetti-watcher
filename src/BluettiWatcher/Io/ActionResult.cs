namespace BluettiWatcher.Io;

internal sealed record ActionResult(bool Ok, int ExitCode, string CommandLine, string LastLine)
{
    public bool DryRun => ExitCode == DryRunExit;
    public const int DryRunExit = -2;
}
