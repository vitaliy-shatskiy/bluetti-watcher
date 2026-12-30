using BluettiWatcher.Update;
using static BluettiWatcher.Tests.Update.Ux;

namespace BluettiWatcher.Tests.Update;

public sealed class UpdateStateFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "bluetti-watcher-upd-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _log = [];

    public UpdateStateFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string File_ => UpdateStateFile.PathOf(_dir);

    [Fact]
    public void Load_WhatWasSaved_ComesBackWhole()
    {
        var state = Offered() with
        {
            InstallTriedAt = Noon, Told = V221, AutoRun = V220,
            Attempt = new UpdateAttempt(V220, V221, Noon), Failed = new UpdateFailure(V221, "health"),
        };
        Assert.True(UpdateStateFile.TrySave(_dir, state, _log.Add));
        Assert.Equal(state, UpdateStateFile.Load(_dir, _log.Add));
        Assert.Contains("\"highest\":\"2.2.1\"", File.ReadAllText(File_), StringComparison.Ordinal);
        Assert.Empty(_log);
    }

    [Fact]
    public void Load_NoFile_IsEmptyWithTheSwitchOff()
    {
        Assert.Equal(new UpdateState(), UpdateStateFile.Load(_dir, _log.Add));
        Assert.Equal(new UpdateState(), UpdateStateFile.Load(Path.Combine(_dir, "none"), _log.Add));
        Assert.Empty(_log);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{ "auto": true, "triedAt": "2026-12""")]
    [InlineData("""{ "auto": true, "highest": "new" }""")]
    [InlineData("""{ "auto": true, "latest": { "version": 5 } }""")]
    [InlineData("""{ "auto": true, "attempt": {} }""")]
    [InlineData("""{ "auto": true, "latest": { "version": null, "signedAt": "2026-12-30T10:00:00Z" } }""")]
    public void Load_FileThatDoesNotParse_IsKeptAsideAndTheSwitchIsOff(string text)
    {
        File.WriteAllText(File_, text);
        Assert.Equal(new UpdateState(), UpdateStateFile.Load(_dir, _log.Add));
        Assert.False(File.Exists(File_));
        Assert.Equal(text, File.ReadAllText(File_ + ".bad"));
        Assert.Single(_log);
    }

    // another version's file: the fields this one knows are read, the switch among them
    [Fact]
    public void Load_FieldsOfAnotherVersion_AreIgnored()
    {
        File.WriteAllText(File_, """{ "auto": true, "channel": { "name": "x" }, "highest": "2.2.1" }""");
        Assert.Equal(new UpdateState { Auto = true, Highest = V221 }, UpdateStateFile.Load(_dir, _log.Add));
    }

    [Fact]
    public void Load_FileThatCannotBeReadNow_IsUnknownAndStays()
    {
        Assert.True(UpdateStateFile.TrySave(_dir, Offered(), _log.Add));
        using (new FileStream(File_, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Null(UpdateStateFile.Load(_dir, _log.Add));
        Assert.Equal(Offered(), UpdateStateFile.Load(_dir, _log.Add));
    }

    [Fact]
    public void TrySave_FileThatCannotBeWritten_SaysSoAndKeepsTheOldState()
    {
        Assert.True(UpdateStateFile.TrySave(_dir, Offered(), _log.Add));
        File.SetAttributes(File_, FileAttributes.ReadOnly);
        try { Assert.False(UpdateStateFile.TrySave(_dir, new UpdateState(), _log.Add)); }
        finally { File.SetAttributes(File_, FileAttributes.Normal); }
        Assert.Single(_log);
        Assert.Equal(Offered(), UpdateStateFile.Load(_dir, _log.Add));
    }
}
