using BluettiWatcher.Install;

namespace BluettiWatcher;

/// <summary>
/// What the command line asks for; <see cref="Message"/> is the argument error for <see cref="CliAction.Error"/>, the
/// options are those of <see cref="CliAction.Install"/> and <see cref="CliAction.Uninstall"/>.
/// </summary>
internal sealed record CliRequest(CliAction Action, string Message = "", InstallOptions? Install = null, UninstallOptions? Uninstall = null);
