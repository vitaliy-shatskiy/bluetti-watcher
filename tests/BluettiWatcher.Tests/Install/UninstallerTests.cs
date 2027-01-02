using System.ComponentModel;
using BluettiWatcher.Install;
using BluettiWatcher.Install.Windows;
using static BluettiWatcher.Tests.Install.UninstallTestWorld;

namespace BluettiWatcher.Tests.Install;

/// <summary>The uninstall on a temp installation with fake tasks, processes and service: its order, what stays, what it refuses.</summary>
public sealed class UninstallerTests : IDisposable
{
    private readonly UninstallTestWorld _w = new();

    public void Dispose() => _w.Dispose();

    private string LastError => _w.Error.ToString().TrimEnd().Split(Environment.NewLine)[^1];

    private string Data(string name) => Path.Combine(_w.Paths.Data, name);

    [Fact]
    public async Task Everything_goes_in_order_and_the_service_is_asked_on_the_port_of_its_task()
    {
        _w.Installed();
        _w.Tasks.Put(UpdateTaskName, TaskOf(@"C:\Windows\System32\conhost.exe", $"--headless pwsh -File \"{_w.Paths.Data}\\update\\2.3.0\\pkg\\tools\\update-run.ps1\""));
        _w.Tasks.Put(EndTask, TaskOf(_w.Paths.ServiceExe, "power-mode end"));
        _w.Processes.Running.Add(new FolderProcess(8, Path.Combine(_w.Paths.Data, "update", "2.3.0", "pkg", "bin", "BluettiWatcher.exe")));

        Assert.Equal(0, await _w.RunAsync());

        Assert.Equal([$"stop {UpdateTaskName}", $"delete {UpdateTaskName}", "end update", "normal on 18999", $"disable {LogonTaskName}", $"stop {LogonTaskName}", "end bin", "power-mode off",
            $"delete {LogonTaskName}", $"delete {EndTask}", $"wake {WakeTaskName}", $"delete {WakeTaskName}", "shortcuts, bin there"], _w.Calls);
        Assert.Equal(["cloud-token.json", "config.json", "modes.json", "service.log", "station.db"],
            Directory.EnumerateFileSystemEntries(_w.Paths.Data).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("", _w.Error.ToString());
    }

    [Fact]
    public async Task A_second_run_changes_nothing_and_exits_0()
    {
        await _w.Installed().RunAsync();
        var tree = _w.Tree();
        _w.Calls.Clear();

        Assert.Equal(0, await _w.RunAsync());

        Assert.Equal(tree, _w.Tree());
        // each of these looks by itself whether there is anything to do
        Assert.Equal(["power-mode off", "shortcuts, bin gone"], _w.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task With_no_installation_nothing_is_made_and_it_exits_0(bool deleteData)
    {
        var tree = _w.Tree();
        Assert.Equal(0, await _w.RunAsync(deleteData));
        Assert.Equal(tree, _w.Tree());
    }

    [Fact]
    public async Task The_files_of_the_user_stay_byte_for_byte_with_the_mode_he_had_chosen()
    {
        _w.Installed();
        string[] names = ["config.json", "modes.json", "station.db", "cloud-token.json", "service.log"];
        var before = names.Select(n => File.ReadAllBytes(Data(n))).ToList();
        _w.Service = () => { File.WriteAllText(Data("modes.json"), "normal is held"); return null; };

        Assert.Equal(0, await _w.RunAsync());

        Assert.Equal(before, names.Select(n => File.ReadAllBytes(Data(n))));
        Assert.True(File.Exists(Path.Combine(_w.FlagFolder, "power-mode.json")));
    }

    [Fact]
    public async Task With_delete_data_the_data_and_the_flag_folder_go_and_nothing_else()
    {
        _w.Installed();
        string other = Path.Combine(_w.Root, "home", "other.txt");
        Put(other, "x");
        File.SetAttributes(Data("station.db"), FileAttributes.ReadOnly);

        Assert.Equal(0, await _w.RunAsync(deleteData: true));

        Assert.Equal(["home", @"home\other.txt = 78", "shared"], _w.Tree());
    }

    [Fact]
    public async Task A_service_that_does_not_switch_is_replaced_by_the_command_before_and_after_it_stops()
    {
        _w.Installed().Service = () => "it did not answer";
        Assert.Equal(0, await _w.RunAsync());
        Assert.Equal(["normal on 18999", "power-mode off", $"disable {LogonTaskName}", $"stop {LogonTaskName}", "end bin", "power-mode off"], _w.Calls.Take(6));
        Assert.Contains("The service did not switch to the mode Normal (it did not answer)", _w.Output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_mode_that_is_not_put_back_is_said_and_the_rest_goes()
    {
        _w.Installed().Service = () => throw new InvalidOperationException("broken");
        _w.Off = "the lock is held";
        Assert.Equal(1, await _w.RunAsync());
        Assert.Equal("[failed] What the power mode changed was not put back: the lock is held", LastError);
        Assert.False(Directory.Exists(_w.Paths.Bin));
        Assert.Null(_w.Tasks.Read(LogonTaskName));
    }

    [Fact]
    public async Task Changes_the_journal_still_holds_are_named_once()
    {
        _w.Installed();
        Put(Data("modes-journal.jsonl"), """{"seq":1,"kind":"applied","modeId":"eco","typeId":"display.brightness","key":"display:1"}""" + "\n");
        Assert.Equal(1, await _w.RunAsync());
        Assert.Contains("[failed] Some changes of the power mode may still be on (display.brightness)", LastError, StringComparison.Ordinal);
        Assert.Equal(0, await _w.RunAsync());
    }

    [Fact]
    public async Task While_an_install_is_at_work_it_exits_2_and_changes_nothing()
    {
        _w.Installed();
        var tree = _w.Tree();
        using (new FileStream(_w.Paths.LockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Equal(2, await _w.RunAsync(deleteData: true));
        Assert.Equal(tree, _w.Tree());
        Assert.Empty(_w.Calls);
        Assert.Equal("[busy] Another installation, update or removal of Bluetti Watcher is running", LastError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // it may not even be read
    public async Task A_logon_task_registered_elevated(bool unreadable)
    {
        _w.Installed();
        _w.Tasks.Put(LogonTaskName, _w.Tasks.Read(LogonTaskName)! with { Sddl = InstallWorld.ElevatedList });   // put by Installed
        if (unreadable) _w.Tasks.OnRead = () => throw new Win32Exception(5);
        var tree = _w.Tree();
        Assert.Equal(2, await _w.RunAsync(deleteData: true));
        Assert.Equal(tree, _w.Tree());
        Assert.Empty(_w.Calls);
        Assert.StartsWith("[needs-admin] ", LastError, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("S-1-5-21-1-2-3-1002", 2)]
    [InlineData(null, 0)]   // nobody is signed in: a service, a CI runner
    public async Task Another_account_than_the_signed_in_one(string? signedIn, int exit)
    {
        _w.Installed();
        _w.World = _w.World with { SessionUser = () => signedIn };
        var tree = _w.Tree();
        Assert.Equal(exit, await _w.RunAsync());
        if (signedIn is null) return;
        Assert.Equal(tree, _w.Tree());
        Assert.Empty(_w.Calls);
        Assert.StartsWith("[other-user] ", LastError, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // its exe was still about to register the task
    public async Task An_update_handed_over_while_the_service_ends(bool registered)
    {
        _w.Installed();
        string exe = Path.Combine(_w.Paths.Data, "update", "2.4.0", "pkg", "bin", InstallPaths.ExeName);
        _w.Service = () =>
        {
            _w.Processes.Running.Add(new FolderProcess(8, exe));
            if (registered) _w.Tasks.Put(UpdateTaskName, TaskOf(@"C:\Windows\System32\conhost.exe", $"--headless \"{exe}\" --update-run"));
            return null;
        };
        Assert.Equal(0, await _w.RunAsync());
        Assert.Null(_w.Tasks.Read(UpdateTaskName));
        Assert.Empty(_w.Processes.Running);
    }

    [Fact]
    public async Task The_exe_beside_the_uninstaller_may_do_it()
    {
        _w.Installed();
        _w.World = _w.World with { Process = Path.Combine(_w.Root, "home", "Programs", "Bluetti Watcher", InstallPaths.ExeName) };
        Assert.Equal(0, await _w.RunAsync(deleteData: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_held_file_is_named_and_the_rest_goes(bool deleteData)
    {
        _w.Installed();
        string held = Path.Combine(_w.Paths.Bin, "held.dll");
        Put(held, "x");
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal(1, await _w.RunAsync(deleteData));
        Assert.Equal($"[file-held] A file of Bluetti Watcher is in use: {held}", LastError);
        Assert.Equal([held], Directory.EnumerateFileSystemEntries(_w.Paths.Bin));
        Assert.Equal(!deleteData, File.Exists(Data("station.db")));
        Assert.Equal(0, await _w.RunAsync(deleteData));
        Assert.Equal(!deleteData, Directory.Exists(_w.Paths.Data));
    }

    /// <summary>A program the service had started (schtasks) outlives it by a moment, and its working folder is the data folder.</summary>
    [Theory]
    [InlineData(3, 0)]
    [InlineData(int.MaxValue, 1)]
    public async Task The_data_folder_that_is_held_is_tried_again(int freeAfter, int exit)
    {
        _w.Installed();
        int waits = 0;
        var folder = new DirectoryInfo(_w.Paths.Data);
        folder.Attributes |= FileAttributes.ReadOnly;   // refuses its own removal, not that of the files in it
        _w.World = _w.World with { Delay = (_, _) => { if (++waits == freeAfter) folder.Attributes = FileAttributes.Directory; return Task.CompletedTask; } };
        int ended = await _w.RunAsync(deleteData: true);
        bool stayed = folder.Exists && Directory.Exists(_w.Paths.Data);
        if (stayed) folder.Attributes = FileAttributes.Directory;   // for the cleanup of the test
        Assert.Equal((exit, exit == 1), (ended, stayed));
        Assert.Equal(exit == 0 ? "" : $"[file-held] A file of Bluetti Watcher is in use: {_w.Paths.Data}", LastError);
    }

    [Fact]
    public async Task A_process_that_cannot_be_ended_is_named()
    {
        _w.Installed().Processes.Immortal.Add(7);
        Assert.Equal(1, await _w.RunAsync());
        Assert.Equal($"[file-held] A file of Bluetti Watcher is in use: {_w.Paths.ServiceExe} (pid 7)", LastError);
    }

    [Fact]
    public async Task Tasks_of_the_same_names_that_are_not_ours_stay()
    {
        _w.Installed();
        foreach (string name in new[] { LogonTaskName, UpdateTaskName, EndTask }) _w.Tasks.Put(name, TaskOf(@"C:\Tools\backup.exe", "--port 5"));
        _w.Tasks.Put(WakeTaskName, ForeignWake);
        _w.Processes.Running.Clear();
        Assert.Equal(0, await _w.RunAsync());
        Assert.Equal(["power-mode off", "shortcuts, bin there"], _w.Calls);
        foreach (string name in new[] { LogonTaskName, UpdateTaskName, EndTask, WakeTaskName })
            Assert.Contains($"The task '{name}' is not one of Bluetti Watcher; it was left as it is.", _w.Output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_logon_task_windows_does_not_let_go_is_named_and_the_rest_goes()
    {
        _w.Installed().Tasks.Before = call => { if (call.EndsWith(LogonTaskName, StringComparison.Ordinal)) throw new Win32Exception(5, $"could not {call}"); };
        Assert.Equal(1, await _w.RunAsync());
        Assert.Equal("[task-refused] Windows refused the scheduled task of Bluetti Watcher", LastError);
        Assert.Contains($"could not delete {LogonTaskName}", _w.Output.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(_w.Paths.Bin));
    }

    [Fact]
    public async Task A_wake_task_and_a_shortcut_of_ours_that_stay_are_failures()
    {
        const string link = @"C:\Desktop\Bluetti Watcher.lnk";
        _w.Installed().Shortcuts = [(link, "access denied")];
        Assert.Equal(1, await _w.RunAsync());
        Assert.Equal($"[file-held] A file of Bluetti Watcher is in use: {link}", LastError);
        Assert.Contains($"{link} could not be deleted (access denied)", _w.Output.ToString(), StringComparison.Ordinal);

        _w.Installed().Shortcuts = [];
        _w.Wake = "the wake task stays";
        Assert.Equal(1, await _w.RunAsync());
        Assert.Equal("[task-refused] Windows refused the scheduled task of Bluetti Watcher", LastError);
        Assert.Contains("the wake task stays", _w.Output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 0, "")]
    [InlineData("it is not ours", 1, "[failed] it is not ours")]
    public async Task With_wake_only_the_wake_task_goes_and_nothing_else(string? refused, int exit, string error)
    {
        _w.Installed().Wake = refused;
        _w.World = _w.World with { Process = _w.Paths.Exe };   // the installed exe may do it: no file goes
        var tree = _w.Tree();
        Assert.Equal(exit, await _w.RunAsync(new UninstallOptions(WakeOnly: true)));
        Assert.Equal(refused is null ? [$"wake {WakeTaskName}", $"delete {WakeTaskName}"] : [$"wake {WakeTaskName}"], _w.Calls);
        Assert.Equal(tree, _w.Tree());
        Assert.Equal(error, LastError);
    }

    [Fact]
    public async Task What_only_an_administrator_can_remove_stays_and_is_named_with_its_command()
    {
        _w.Installed().Tasks.Put(BrokerTask, TaskOf(@"C:\Program Files\BluettiWatcher\broker\bin\BluettiWatcher.exe", "--broker"));
        Assert.Equal(0, await _w.RunAsync());
        Assert.NotNull(_w.Tasks.Read(BrokerTask));
        Assert.Contains($"Unregister-ScheduledTask -TaskName {BrokerTask}", _w.Output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Folders_config_json_names_outside_the_programs_own_are_never_deleted()
    {
        string data = Path.Combine(_w.Root, "documents"), token = Path.Combine(_w.Root, "secrets", "token.json");
        Put(Path.Combine(data, "letter.txt"), "x");
        Put(token, "x");
        static string Json(string path) => path.Replace(@"\", @"\\", StringComparison.Ordinal);
        _w.Installed($$"""{"dataDir":"{{Json(data)}}","cloudTokenPath":"{{Json(token)}}"}""");

        Assert.Equal(1, await _w.RunAsync(deleteData: true));

        Assert.True(File.Exists(Path.Combine(data, "letter.txt")));
        Assert.True(File.Exists(token));
        Assert.Contains($"{data} was kept", _w.Output.ToString(), StringComparison.Ordinal);
        Assert.Contains($"{token} was kept", _w.Output.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(_w.Paths.Data));
    }

    [Fact]
    public async Task A_config_that_does_not_parse_keeps_nothing_from_going()
    {
        _w.Installed("{ not json");
        Assert.Equal(0, await _w.RunAsync(deleteData: true));
        Assert.False(Directory.Exists(_w.Paths.Data));
    }

    public static TheoryData<string, string, string> Foreign => new()
    {
        // data directory, flag folder, exe; {0} is the test's own folder
        { @"{0}\home", @"{0}\shared\BluettiWatcher", @"{0}\temp\x.exe" },
        { @"{0}\elsewhere\bluetti-watcher", @"{0}\shared\BluettiWatcher", @"{0}\temp\x.exe" },
        { @"{0}\home\bluetti-watcher\..", @"{0}\shared\BluettiWatcher", @"{0}\temp\x.exe" },
        { @"bluetti-watcher", @"{0}\shared\BluettiWatcher", @"{0}\temp\x.exe" },
        { @"{0}\home\bluetti-watcher", @"{0}\shared", @"{0}\temp\x.exe" },
        { @"{0}\home\bluetti-watcher", @"BluettiWatcher", @"{0}\temp\x.exe" },
        { @"{0}\home\bluetti-watcher", @"{0}\shared\BluettiWatcher", @"{0}\home\bluetti-watcher\bin\BluettiWatcher.exe" },
    };

    [Theory]
    [MemberData(nameof(Foreign))]
    public async Task A_folder_that_is_not_the_programs_own_and_a_run_from_inside_it_are_refused(string data, string flagFolder, string exe)
    {
        _w.Installed();
        Put(Path.Combine(_w.Root, "elsewhere", "bluetti-watcher", "x.txt"), "x");
        _w.World = _w.World with { Paths = new InstallPaths(_w.Here(data)), FlagFolder = _w.Here(flagFolder), Process = _w.Here(exe) };
        var tree = _w.Tree();

        Assert.Equal(2, await _w.RunAsync(deleteData: true));

        Assert.Equal(tree, _w.Tree());
        Assert.Empty(_w.Calls);
    }
}
