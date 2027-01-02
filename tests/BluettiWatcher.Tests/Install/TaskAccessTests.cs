using System.ComponentModel;
using System.Security.AccessControl;
using System.Security.Principal;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>The access list of a task read back: a whitelist over every entry, and the grant of the user's full control.</summary>
public sealed class TaskAccessTests
{
    private const string Me = "S-1-5-21-1-2-3-1001";
    private const string Ours = $"(A;;FA;;;BA)(A;;FA;;;SY)(A;;FA;;;{Me})";

    private readonly FakeScheduledTasks _tasks = new();

    [Theory]
    // ours, as written and as Windows may give it back
    [InlineData($"D:P{Ours}")]
    [InlineData($"O:BAG:SYD:P{Ours}")]
    [InlineData($"D:P(A;;FA;;;S-1-5-32-544)(A;;FA;;;S-1-5-18)(A;;0x1f01ff;;;{Me})")]
    [InlineData($"D:P{Ours}S:(AU;FA;FA;;;WD)")]
    [InlineData($"D:P(A;;0x1f01ff;;;BA)(A;;0x1f01ff;;;SY)(A;;0x1f01ff;;;{Me})")]
    // what the Task Scheduler adds on top of ours: read-only and inherited entries
    [InlineData($"D:AI{Ours}(A;;FR;;;{Me})(A;ID;0x1f019f;;;BA)(A;ID;0x1f019f;;;SY)(A;ID;FA;;;BA)(A;;FR;;;S-1-5-21-1-1001)")]
    [InlineData($"D:P{Ours}(A;;FR;;;WD)(A;;GR;;;AU)(A;;0x120089;;;S-1-5-32-545)(A;;0x80000000;;;IU)")]
    [InlineData($"D:(A;ID;0x1f019f;;;BA)(A;ID;0x1f019f;;;SY)(A;;FA;;;{Me})")]
    public void Problem_TheThreeFullAndOthersReading_None(string sddl) => Assert.Null(TaskAccess.Problem(sddl, Me));

    [Theory]
    // other entry types and any deny
    [InlineData($"D:P{Ours}(OA;;FA;;;WD)", "OA;;FA;;;WD")]
    [InlineData($"D:P{Ours}(XA;;FA;;;WD)", "XA;;FA;;;WD")]
    [InlineData($"D:P{Ours}(a;;FA;;;WD)", "a;;FA;;;WD")]
    [InlineData($"D:P{Ours}(a;;FR;;;WD)", "a;;FR;;;WD")]
    [InlineData($"D:P{Ours}(A;;FR;bf967aba-0de6-11d0-a285-00aa003049e2;;WD)", "bf967aba")]
    [InlineData($"D:P{Ours}(AU;;FA;;;WD)", "AU;;FA;;;WD")]
    [InlineData($"D:P(D;;FA;;;BA){Ours}", "D;;FA;;;BA")]
    [InlineData($"D:P(D;;FA;;;{Me}){Ours}", $"D;;FA;;;{Me}")]
    [InlineData($"D:P{Ours}(D;;FR;;;WD)", "D;;FR;;;WD")]
    // masks and rights
    [InlineData($"D:P{Ours}(A;;0x100120089;;;WD)", "0x100120089")]
    [InlineData($"D:P{Ours}(A;;WD;;;WD)", "A;;WD;;;WD")]
    [InlineData($"D:P{Ours}(A;;WO;;;AU)", "A;;WO;;;AU")]
    [InlineData($"D:P{Ours}(A;;GW;;;AU)", "A;;GW;;;AU")]
    [InlineData($"D:P{Ours}(A;;GA;;;AU)", "A;;GA;;;AU")]
    [InlineData($"D:P{Ours}(A;;0x1200a9;;;AU)", "0x1200a9")]
    [InlineData($"D:P{Ours}(A;;0x1f019f;;;AU)", "0x1f019f")]
    [InlineData($"D:P{Ours}(A;;FRFX;;;WD)", "FRFX")]
    [InlineData($"D:P{Ours}(A;;FA;;;WD)", "A;;FA;;;WD")]
    [InlineData($"D:P{Ours}(A;;CC;;;WD)", "CC")]
    [InlineData($"D:P{Ours}(A;SA;FR;;;WD)", "SA")]
    [InlineData($"D:P{Ours}(A;;FR;;WD)", "A;;FR;;WD")]
    // our three, each required with full control on the task itself
    [InlineData($"D:P(A;;FA;;;SY)(A;;FA;;;{Me})", "no full control for BA in ")]
    [InlineData($"D:P(A;;FA;;;BA)(A;;FA;;;{Me})", "no full control for SY in ")]
    [InlineData("D:P(A;;FA;;;BA)(A;;FA;;;SY)", "no full control for owner in ")]
    [InlineData($"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FR;;;{Me})", "no full control for owner in ")]
    [InlineData($"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FRFX;;;{Me})", "no full control for owner in ")]
    [InlineData($"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;IO;FA;;;{Me})", "no full control for owner in ")]
    [InlineData("D:(A;ID;0x1f019f;;;BA)(A;ID;0x1f019f;;;SY)(A;ID;FA;;;BA)(A;;FR;;;S-1-5-21-1-1001)", "no full control for owner in ")]
    [InlineData("D:P", "no full control for BA, SY, owner in ")]
    [InlineData("O:BAG:SY", "not an access list that can be read")]
    [InlineData("not an sddl", "not an access list that can be read")]
    public void Problem_AnythingElse_Named(string sddl, string named) =>
        Assert.Contains(named, TaskAccess.Problem(sddl, Me), StringComparison.Ordinal);

    // Windows writes the built-in Administrator, whatever its name, as LA: a PC used under that account, a GitHub runner too
    [Fact]
    public void Problem_BuiltInAdministratorWrittenAsAnAlias_TheUserOnlyWhenItIsThatAccount()
    {
        const string list = "D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FA;;;LA)";
        string administrator = new SecurityIdentifier("LA").Value;
        Assert.Equal(list, new RawSecurityDescriptor(TaskAccess.FullControl(administrator)).GetSddlForm(AccessControlSections.Access));
        Assert.Null(TaskAccess.Problem(list, administrator));
        Assert.Contains("LA may FA", TaskAccess.Problem(list, Me), StringComparison.Ordinal);
    }

    [Fact]
    public void FullControl_ListToRegisterWith_TheThreeAlone() => Assert.Equal($"D:P{Ours}", TaskAccess.FullControl(Me));

    private void Put(string sddl) => _tasks.Put("t", new ScheduledTaskInfo("<Task/>", sddl, ScheduledTaskState.Ready, Enabled: true));

    [Fact]
    public void Grant_UserHasFullControlAlready_WritesNothing()
    {
        Put($"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FR;;;{Me})");
        Assert.Null(TaskAccess.Grant(_tasks, "t", Me));
        Assert.Equal(TaskAccess.FullControl(Me), _tasks.Read("t")?.Sddl);
        Assert.Null(TaskAccess.Grant(_tasks, "t", Me));
        Assert.Equal(["security t"], _tasks.Calls);
    }

    [Fact]
    public void Grant_RefusedOrNoTask_SaysWhy()
    {
        Assert.Equal("there is no task 't'", TaskAccess.Grant(_tasks, "t", Me));
        Put("D:P(A;;FA;;;BA)");
        _tasks.Before = _ => throw new Win32Exception(5, "denied");
        Assert.Equal("the user has no full control of the task 't': denied: the task was created with administrator rights. Delete 't' in Windows' Task Scheduler, opened as administrator, then install Bluetti Watcher again",
            TaskAccess.Grant(_tasks, "t", Me));
    }
}
