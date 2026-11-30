namespace BluettiWatcher;

/// <summary>What the command line asks for; <see cref="Message"/> is the argument error for <see cref="CliAction.Error"/>.</summary>
internal sealed record CliRequest(CliAction Action, string Message = "");
