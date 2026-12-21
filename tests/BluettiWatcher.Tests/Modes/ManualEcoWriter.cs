using BluettiWatcher.Modes;

namespace BluettiWatcher.Tests.Modes;

/// <summary>The production flag writer on a <see cref="ManualEcoWorld"/>'s stand-in tools.</summary>
internal static class ManualEcoWriter
{
    public static IFlagWordWriter New(ManualEcoWorld world) => new SwitchFlagWordWriter(world.Config, world.Log.Add, world.Env, world.Clock);
}
