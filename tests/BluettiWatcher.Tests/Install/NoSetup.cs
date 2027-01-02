using BluettiWatcher.Install;

namespace BluettiWatcher.Tests.Install;

/// <summary>For the tests of other command lines: a setup command that is reached fails the test and changes nothing on this PC.</summary>
internal static class NoSetup
{
    public static SetupCommands Commands { get; } = new((_, _, _) => throw Reached(), (_, _, _) => throw Reached(), (_, _) => throw Reached(), (_, _) => throw Reached());

    private static InvalidOperationException Reached() => new("the line started a setup command");
}
