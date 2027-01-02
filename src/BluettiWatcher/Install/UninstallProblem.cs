namespace BluettiWatcher.Install;

/// <summary>What kept an uninstall from its end: a code the wizard knows and a sentence for the user.</summary>
internal sealed record UninstallProblem(string Code, string Text)
{
    /// <summary>An install, an update or another uninstall is at work; nothing was changed.</summary>
    public const string Busy = "busy";
    /// <summary>A file or a process stays; the sentence ends with ": " and its path.</summary>
    public const string FileHeld = "file-held";
    /// <summary>Windows did not let a scheduled task of ours be read or removed.</summary>
    public const string TaskRefused = "task-refused";
    public const string Failed = "failed";

    /// <summary>One line, whatever Windows put into its message.</summary>
    public override string ToString() => $"[{Code}] {Text.ReplaceLineEndings(" ")}";
}
