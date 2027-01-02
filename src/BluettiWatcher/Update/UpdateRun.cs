using BluettiWatcher.Install;

namespace BluettiWatcher.Update;

/// <summary>The commands <c>--update-register</c> (registers and starts the temporary update task) and <c>--update-run</c> (that task's run).</summary>
internal static class UpdateRun
{
    public static Task<int> RegisterAsync(TextWriter output, TextWriter error) =>
        SetupCommands.NotImplementedAsync("--update-register", error);

    public static Task<int> RunAsync(TextWriter output, TextWriter error) =>
        SetupCommands.NotImplementedAsync("--update-run", error);
}
