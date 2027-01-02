using System.ComponentModel;
using BluettiWatcher.Install.Windows;

namespace BluettiWatcher.Tests.Install;

/// <summary>Tasks in memory; <see cref="Calls"/> keeps the order of the changes, <see cref="Before"/> lets a test act, or throw, at any of them.</summary>
internal sealed class FakeScheduledTasks : IScheduledTasks
{
    private const int NotFound = 2;
    private readonly Dictionary<string, ScheduledTaskInfo> _tasks = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Calls { get; } = [];
    public Action<string>? Before { get; set; }

    public void Put(string name, ScheduledTaskInfo task) => _tasks[name] = task;

    /// <summary>Lets a test throw, or hang, at a read.</summary>
    public Action? OnRead { get; set; }

    public ScheduledTaskInfo? Read(string name)
    {
        OnRead?.Invoke();
        return _tasks.GetValueOrDefault(name);
    }

    public void Register(string name, string xml, string sddl)
    {
        Say($"register {name}");
        bool enabled = !SettingsDisabled(xml);
        _tasks[name] = new ScheduledTaskInfo(xml, sddl, enabled ? ScheduledTaskState.Ready : ScheduledTaskState.Disabled, enabled);
    }

    public void SetSecurity(string name, string sddl) => Change($"security {name}", name, t => t with { Sddl = sddl });

    public void SetEnabled(string name, bool enabled) =>
        Change($"{(enabled ? "enable" : "disable")} {name}", name, t => t with { Enabled = enabled, State = enabled ? ScheduledTaskState.Ready : ScheduledTaskState.Disabled });

    public void SetTriggerTime(string name, DateTimeOffset at) => Change($"time {name} {at:O}", name, t => t);

    public void Start(string name) => Change($"start {name}", name, t => t with { State = ScheduledTaskState.Running });

    public void Stop(string name) => Change($"stop {name}", name, t => t with { State = t.Enabled ? ScheduledTaskState.Ready : ScheduledTaskState.Disabled });

    public bool Delete(string name)
    {
        Say($"delete {name}");
        return _tasks.Remove(name);
    }

    private static bool SettingsDisabled(string xml)
    {
        int at = xml.IndexOf("<Settings>", StringComparison.Ordinal);
        return at >= 0 && xml[at..].Contains("<Enabled>false</Enabled>", StringComparison.Ordinal);
    }

    private void Change(string call, string name, Func<ScheduledTaskInfo, ScheduledTaskInfo> change)
    {
        if (!_tasks.TryGetValue(name, out var task)) throw new Win32Exception(NotFound);
        Say(call);
        _tasks[name] = change(task);
    }

    private void Say(string call)
    {
        Before?.Invoke(call);
        Calls.Add(call);
    }
}
