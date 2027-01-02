using System.Globalization;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>
/// The scheduler in memory that keeps the time of a trigger in the task's XML, as the real one does: the instant in an
/// offset of its own (<see cref="Offset"/>). <see cref="OnRead"/> lets a test act, or throw, at a read.
/// </summary>
internal sealed class WakeTaskScheduler : IScheduledTasks
{
    public FakeScheduledTasks Inner { get; } = new();
    public TimeSpan Offset { get; set; } = TimeSpan.FromHours(3);
    /// <summary>How wrong the time is kept.</summary>
    public TimeSpan Error { get; set; }
    public Action? OnRead { get; set; }

    public ScheduledTaskInfo? Read(string name)
    {
        OnRead?.Invoke();
        return Inner.Read(name);
    }

    public void SetTriggerTime(string name, DateTimeOffset at)
    {
        Inner.SetTriggerTime(name, at);
        var task = Inner.Read(name)!;   // the inner call throws for a task that is not there
        string kept = (at + Error).ToOffset(Offset).ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        const string open = "<StartBoundary>";
        int from = task.Xml.IndexOf(open, StringComparison.Ordinal) + open.Length;
        int to = task.Xml.IndexOf("</StartBoundary>", StringComparison.Ordinal);
        Inner.Put(name, task with { Xml = task.Xml[..from] + kept + task.Xml[to..] });
    }

    public void Register(string name, string xml, string sddl) => Inner.Register(name, xml, sddl);
    public void SetSecurity(string name, string sddl) => Inner.SetSecurity(name, sddl);
    public void SetEnabled(string name, bool enabled) => Inner.SetEnabled(name, enabled);
    public void Start(string name) => Inner.Start(name);
    public void Stop(string name) => Inner.Stop(name);
    public bool Delete(string name) => Inner.Delete(name);
}
