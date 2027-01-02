using System.Globalization;
using BluettiWatcher.Tests.Update;

/// <summary>
/// The child of <see cref="UpdateCutTests"/>: .NET calls this type, by its name and outside any namespace, before Main when
/// DOTNET_STARTUP_HOOKS names this assembly. Nothing else sets that variable.
/// </summary>
internal static class StartupHook
{
    public static void Initialize()
    {
        if (Environment.GetEnvironmentVariable(UpdateCutTests.DataVariable) is not { } data) return;
        static int Number(string variable) => int.Parse(Environment.GetEnvironmentVariable(variable)!, CultureInfo.InvariantCulture);   // the parent sets all three
        var world = new UpdateRunWorld(data, Number(UpdateCutTests.StepVariable)) { Uptime = TimeSpan.FromSeconds(Number(UpdateCutTests.UptimeVariable)) };
        // The hook is synchronous by contract.
        Environment.Exit(Task.Run(world.RunAsync).GetAwaiter().GetResult());
    }
}
