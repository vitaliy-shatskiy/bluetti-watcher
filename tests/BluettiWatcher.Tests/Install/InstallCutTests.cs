using BluettiWatcher.Install;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>
/// The process ends, or the PC goes dark, before any step of a run. What is left is the disk and the scheduler as they are
/// at that moment: an image of both is taken before each step, and the next run starts from it. No code of the run that was
/// cut, no finally either, has touched the image.
/// </summary>
public sealed class InstallCutTests
{
    /// <summary>An image before each step of one run, and the one after its end.</summary>
    private static async Task<List<InstallImage>> CutEverywhereAsync(InstallWorld world, InstallOptions options)
    {
        var images = new List<InstallImage>();
        world.Before = step => { if (step != "list" && (images.Count == 0 || images[^1].Before != step)) images.Add(world.TakeImage(step)); };   // a wait asks the same again
        await world.RunAsync(options);
        images.Add(world.TakeImage("the end"));
        return images;
    }

    /// <summary>The next run on the image; fails naming the step when it does not end on a version that passed, running.</summary>
    private static async Task<string> RecoverAsync(InstallImage image, InstallMode mode)
    {
        using var world = InstallWorld.From(image);
        int exit = await world.RunAsync(new InstallOptions(mode));
        string state = $"cut before '{image.Before}', then {mode}: exit {exit}, {InstallWorld.In(world.Paths.Bin)}, {world.TaskState}, marker {File.Exists(world.Paths.DisabledTaskMarker)}, {world.Folders}";
        string version = InstallWorld.In(world.Paths.Bin);
        Assert.True(exit == InstallExit.Done && version is "v1" or "v2" && world.TaskState == ScheduledTaskState.Running
            && !File.Exists(world.Paths.DisabledTaskMarker) && world.Folders == "bin", $"{state}\n{world.Error}");
        return version;
    }

    /// <summary>Each image in a world of its own, in the order of the images.</summary>
    private static Task<string[]> RecoverAllAsync(List<InstallImage> images, InstallMode mode) => Task.WhenAll(images.Select(i => Task.Run(() => RecoverAsync(i, mode))));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // the run is on its way back when it is cut
    public async Task Upgrade_CutBeforeAnyStep_NextRunEndsOnAVersionThatPassed(bool healthy)
    {
        using var world = InstallWorld.Upgrade();
        world.Healthy = () => healthy;
        var images = await CutEverywhereAsync(world, new InstallOptions(InstallMode.Unattended));
        Assert.InRange(images.Count, 20, 60);
        Assert.All(await RecoverAllAsync(images, InstallMode.Attended), v => Assert.Equal("v2", v));
        string[] repaired = await RecoverAllAsync(images, InstallMode.Repair);
        // the new version only once it had answered; one that never did is never kept
        Assert.Equal(healthy ? ["v1", "v2"] : ["v1"], repaired.Distinct());
        int answered = images.FindIndex(i => i.Before.StartsWith("health", StringComparison.Ordinal));
        Assert.All(repaired.Take(answered + 1), v => Assert.Equal("v1", v));
    }

    [Fact]
    public async Task Repair_CutBeforeAnyStep_NextRepairEndsOnAVersionThatPassed()
    {
        using var first = InstallWorld.Upgrade();
        var cut = (await CutEverywhereAsync(first, new InstallOptions(InstallMode.Unattended))).Find(i => i.Before.StartsWith("health", StringComparison.Ordinal));
        using var second = InstallWorld.From(cut!);   // every run asks for the health check
        var images = await CutEverywhereAsync(second, new InstallOptions(InstallMode.Repair));
        Assert.All(await RecoverAllAsync(images, InstallMode.Repair), v => Assert.Equal("v1", v));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // the run is removing what did not answer when it is cut
    public async Task FirstInstall_CutBeforeAnyStep_NextInstallationWorks(bool healthy)
    {
        using var world = new InstallWorld();
        world.Healthy = () => healthy;
        world.PutRelease(2);
        var images = await CutEverywhereAsync(world, new InstallOptions());
        Assert.All(await RecoverAllAsync(images, InstallMode.Attended), v => Assert.Equal("v2", v));
        // a repair has nothing to run until the new version is in place
        var inPlace = images.FindAll(i => InstallWorld.In(Path.Combine(i.Data, "bin")).Length > 0);
        Assert.NotEmpty(inPlace);
        Assert.All(await RecoverAllAsync(inPlace, InstallMode.Repair), v => Assert.Equal("v2", v));
    }
}
