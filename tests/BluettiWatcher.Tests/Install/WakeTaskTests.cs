using System.ComponentModel;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>The wake task as it is registered, read back and removed (design.md §8 Wake during a cut, i), against a scheduler in memory.</summary>
public sealed class WakeTaskTests
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private const string Name = "MyWake";
    private const string Unrelated = """<?xml version="1.0"?><Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Actions><Exec><Command>C:\tools\backup.exe</Command></Exec></Actions></Task>""";

    /// <summary>The task, fixed here: {SID} the user, {SYS} System32.</summary>
    private const string ExpectedTask = """
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Description>Bluetti Watcher: wakes the PC it hibernated during a power cut, to read the station (the action does nothing)</Description></RegistrationInfo>
          <Triggers><TimeTrigger><StartBoundary>2026-01-01T00:00:00</StartBoundary><Enabled>true</Enabled></TimeTrigger></Triggers>
          <Principals><Principal id="Author"><UserId>{SID}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <StartWhenAvailable>false</StartWhenAvailable>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>false</Enabled>
            <Hidden>true</Hidden>
            <WakeToRun>true</WakeToRun>
            <ExecutionTimeLimit>PT1M</ExecutionTimeLimit>
          </Settings>
          <Actions Context="Author"><Exec><Command>{SYS}\conhost.exe</Command><Arguments>--headless &quot;{SYS}\cmd.exe&quot; /d /c exit 0</Arguments></Exec></Actions>
        </Task>
        """;

    private static readonly string Ours = WakeTask.Xml(Sid);

    private readonly FakeScheduledTasks _tasks = new();

    [Fact]
    public void The_task_is_disabled_wakes_the_PC_and_does_nothing_as_the_user_without_elevation() =>
        Assert.Equal(ExpectedTask.Replace("{SID}", Sid, StringComparison.Ordinal).Replace("{SYS}", Environment.GetFolderPath(Environment.SpecialFolder.System), StringComparison.Ordinal),
            Ours, ignoreLineEndingDifferences: true);

    [Fact]
    public void What_the_scheduler_writes_in_other_words_is_still_ours()
    {
        Assert.Null(WakeTask.Problem(Ours, Sid));
        Assert.Null(WakeTask.Problem(Ours.Replace(Sid, $"{Environment.UserDomainName}\\{Environment.UserName}", StringComparison.Ordinal)
            .Replace("<RunLevel>LeastPrivilege</RunLevel>", "", StringComparison.Ordinal).Replace("<StartWhenAvailable>false</StartWhenAvailable>", "", StringComparison.Ordinal), Sid));
    }

    [Theory]
    [InlineData("LeastPrivilege", "HighestAvailable", "elevated")]
    [InlineData("<WakeToRun>true", "<WakeToRun>false", "WakeToRun is not true")]
    [InlineData("<Enabled>false</Enabled>", "<Enabled>true</Enabled>", "not disabled")]
    [InlineData("<Enabled>false</Enabled>", "", "not disabled")]
    [InlineData("</Exec>", "</Exec><Exec><Command>x</Command></Exec>", "not exactly one Exec action")]
    [InlineData("</TimeTrigger>", "<Repetition><Interval>PT5M</Interval></Repetition></TimeTrigger>", "a repetition")]
    [InlineData("</TimeTrigger>", "</TimeTrigger><LogonTrigger/>", "not exactly one TimeTrigger")]
    [InlineData("TimeTrigger>", "LogonTrigger>", "not exactly one TimeTrigger")]
    [InlineData("</Principal>", "</Principal><Principal/>", "not one principal")]
    [InlineData("<StartWhenAvailable>false", "<StartWhenAvailable>true", "StartWhenAvailable")]
    [InlineData(Sid, "S-1-5-18", "another user")]
    [InlineData("InteractiveToken", "Password", "not an interactive token")]
    [InlineData("conhost.exe", "other.exe", "another command")]
    [InlineData("/d /c exit 0", "/d /c del x", "other arguments")]
    [InlineData("<?xml", "xml", "not the XML of a task")]
    public void A_task_that_differs_is_not_ours(string from, string to, string why)
    {
        Assert.Contains(from, Ours, StringComparison.Ordinal);
        Assert.Equal(why, WakeTask.Problem(Ours.Replace(from, to, StringComparison.Ordinal), Sid));
    }

    public static TheoryData<string, string?> Names => new()
    {
        { "BluettiWatcherWake", null },
        { "My Wake-task_1.2", null },
        { new string('n', 100), null },
        { "BluettiWatcher", "service's own task" },
        { "bluettiwatcher", "service's own task" },
        { "BLUETTIWATCHER", "service's own task" },
        { "", "refused: " },
        { new string('n', 101), "refused: " },
        { @"a\b", "refused: " },
        { @"\Microsoft\Windows\x", "refused: " },
        { "x*", "refused: " },
        { "a;b", "refused: " },
        { "a\"b", "refused: " },
        { "abc\n", "refused: " },
        { " lead", "starts or ends" },
        { "trail ", "starts or ends" },
        { "trail.", "starts or ends" },
        { "Wake-Ä", "refused: " },
    };

    [Theory]
    [MemberData(nameof(Names))]
    public void A_name_from_the_config_is_plain_and_never_the_services_own(string name, string? why)
    {
        string? problem = WakeTask.NameProblem(name);
        if (why is null) Assert.Null(problem);
        else Assert.Contains(why, problem, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("BluettiWatcher", "service's own task")]
    [InlineData("bad*name", "refused")]
    public void A_refused_name_reaches_no_task(string name, string why)
    {
        _tasks.Put(name, new ScheduledTaskInfo(Ours, TaskAccess.FullControl(Sid), ScheduledTaskState.Disabled, Enabled: false));
        Assert.Contains(why, WakeTask.Register(_tasks, name, Sid), StringComparison.Ordinal);
        Assert.Contains(why, WakeTask.Remove(_tasks, name, Sid), StringComparison.Ordinal);
        Assert.Empty(_tasks.Calls);
    }

    private void Put(string xml) => _tasks.Put(Name, new ScheduledTaskInfo(xml, "D:", ScheduledTaskState.Disabled, Enabled: false));

    [Fact]
    public void Register_writes_the_task_and_replaces_only_its_own()
    {
        Assert.Null(WakeTask.Register(_tasks, Name, Sid));
        Assert.Equal(["register MyWake"], _tasks.Calls);
        Assert.Equal(new ScheduledTaskInfo(Ours, TaskAccess.FullControl(Sid), ScheduledTaskState.Disabled, Enabled: false), _tasks.Read(Name));
        Assert.Null(WakeTask.Register(_tasks, Name, Sid));
        Assert.Equal(["register MyWake", "delete MyWake", "register MyWake"], _tasks.Calls);
    }

    [Fact]
    public void An_armed_task_is_still_ours_to_replace_and_to_remove()
    {
        string armed = Ours.Replace("<Enabled>false</Enabled>", "<Enabled>true</Enabled>", StringComparison.Ordinal).Replace("2026-01-01T00:00:00", "2026-10-08T01:30:00+03:00", StringComparison.Ordinal);
        Put(armed);
        Assert.Null(WakeTask.Register(_tasks, Name, Sid));
        Assert.Equal(Ours, _tasks.Read(Name)?.Xml);
        Put(armed);
        Assert.Null(WakeTask.Remove(_tasks, Name, Sid));
        Assert.Null(_tasks.Read(Name));
    }

    public static TheoryData<string> ForeignTasks => [Ours.Replace("<WakeToRun>true", "<WakeToRun>false", StringComparison.Ordinal), Unrelated, "not xml"];

    [Theory]
    [MemberData(nameof(ForeignTasks))]
    public void A_foreign_task_of_the_name_is_neither_replaced_nor_deleted(string xml)
    {
        Put(xml);
        foreach (string? line in new[] { WakeTask.Register(_tasks, Name, Sid), WakeTask.Remove(_tasks, Name, Sid) })
        {
            Assert.Contains("'MyWake'", line, StringComparison.Ordinal);
            Assert.Contains("not touched", line, StringComparison.Ordinal);
        }
        Assert.Empty(_tasks.Calls);
        Assert.Equal(xml, _tasks.Read(Name)?.Xml);
    }

    [Theory]
    [InlineData("<WakeToRun>false</WakeToRun>", null, "WakeToRun is not true")]
    [InlineData(null, "D:P(A;;FA;;;WD)", "WD may FA")]
    [InlineData(null, "", "not an access list")]
    public void A_task_that_reads_back_wrong_is_deleted_again(string? wake, string? sddl, string why)
    {
        var tasks = new KeepsOtherwise(_tasks, t => t with
        {
            Xml = wake is null ? t.Xml : t.Xml.Replace("<WakeToRun>true</WakeToRun>", wake, StringComparison.Ordinal),
            Sddl = sddl ?? t.Sddl,
        });
        string? line = WakeTask.Register(tasks, Name, Sid);
        Assert.Contains("was not registered as written", line, StringComparison.Ordinal);
        Assert.Contains(why, line, StringComparison.Ordinal);
        Assert.EndsWith("; removed", line, StringComparison.Ordinal);
        Assert.Null(_tasks.Read(Name));
    }

    [Fact]
    public void A_task_that_cannot_be_read_back_is_deleted_again()
    {
        var tasks = new KeepsOtherwise(_tasks, _ => throw new Win32Exception(1722, "no answer"));   // the name is free, so the first read is the one back
        Assert.Equal("MyWake was not registered as written (read back: no answer); removed", WakeTask.Register(tasks, Name, Sid));
        Assert.Null(_tasks.Read(Name));
    }

    [Fact]
    public void Remove_deletes_ours_and_takes_a_missing_one_as_gone()
    {
        Assert.Null(WakeTask.Remove(_tasks, Name, Sid));
        Assert.Empty(_tasks.Calls);
        Put(Ours);
        Assert.Null(WakeTask.Remove(_tasks, Name, Sid));
        Assert.Null(_tasks.Read(Name));
    }

    [Fact]
    public void A_task_the_user_may_not_change_is_named_with_what_to_do()
    {
        Put(Ours);
        _tasks.Before = _ => throw new Win32Exception(5, "denied");
        foreach (string? line in new[] { WakeTask.Register(_tasks, Name, Sid), WakeTask.Remove(_tasks, Name, Sid) })
            Assert.Contains("Delete 'MyWake' in Windows' Task Scheduler, opened as administrator", line, StringComparison.Ordinal);
    }

    /// <summary>A scheduler that gives a task back otherwise than it was registered.</summary>
    private sealed class KeepsOtherwise(FakeScheduledTasks inner, Func<ScheduledTaskInfo, ScheduledTaskInfo> kept) : IScheduledTasks
    {
        public ScheduledTaskInfo? Read(string name) => inner.Read(name) is { } task ? kept(task) : null;
        public void Register(string name, string xml, string sddl) => inner.Register(name, xml, sddl);
        public void SetSecurity(string name, string sddl) => inner.SetSecurity(name, sddl);
        public void SetEnabled(string name, bool enabled) => inner.SetEnabled(name, enabled);
        public void SetTriggerTime(string name, DateTimeOffset at) => inner.SetTriggerTime(name, at);
        public void Start(string name) => inner.Start(name);
        public void Stop(string name) => inner.Stop(name);
        public bool Delete(string name) => inner.Delete(name);
    }
}
