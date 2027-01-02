using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using BluettiWatcher.Install.Windows.Com;

namespace BluettiWatcher.Install.Windows;

/// <summary><see cref="IScheduledTasks"/> over the Task Scheduler 2.0 COM API.</summary>
internal sealed class WindowsScheduledTasks : IScheduledTasks
{
    private static readonly Guid TaskScheduler = new("0f87369f-a4e5-4cfc-bd3e-73e6154572dd");

    // taskschd.h
    private const int Update = 4;
    private const int CreateOrUpdate = 6;
    private const int DoNotAddPrincipalEntry = 0x10;
    private const int InteractiveToken = 3;
    private const int TimeTrigger = 1;

    private const int AccessList = 4;      // DACL_SECURITY_INFORMATION
    private const int FileNotFound = 2;    // ERROR_FILE_NOT_FOUND

    public ScheduledTaskInfo? Read(string name)
    {
        if (Find(Root(), name) is not { } task) return null;
        ComCalls.Check(task.GetXml(out string? xml), $"read the task '{name}'");
        ComCalls.Check(task.GetSecurityDescriptor(AccessList, out string? sddl), $"read the access list of the task '{name}'");
        ComCalls.Check(task.GetState(out int state), $"read the state of the task '{name}'");
        ComCalls.Check(task.GetEnabled(out bool enabled), $"read the state of the task '{name}'");
        return new ScheduledTaskInfo(xml ?? "", sddl ?? "", (ScheduledTaskState)state, enabled);
    }

    public void Register(string name, string xml, string sddl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(xml);
        ArgumentException.ThrowIfNullOrWhiteSpace(sddl);
        CheckName(name);
        using var security = ComVariant.Create(sddl);
        ComCalls.Check(Root().RegisterTask(name, xml, CreateOrUpdate, default, default, InteractiveToken, RawVariant.Of(security), out _), $"register the task '{name}'");
    }

    public void SetSecurity(string name, string sddl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sddl);
        ComCalls.Check(Get(Root(), name).SetSecurityDescriptor(sddl, DoNotAddPrincipalEntry), $"set the access list of the task '{name}'");
    }

    public void SetEnabled(string name, bool enabled) =>
        ComCalls.Check(Get(Root(), name).SetEnabled(enabled), $"{(enabled ? "enable" : "disable")} the task '{name}'");

    public void SetTriggerTime(string name, DateTimeOffset at)
    {
        string what = $"set the time of the task '{name}'";
        var root = Root();
        ComCalls.Check(Get(root, name).GetDefinition(out var definition), what);
        ComCalls.Check(definition!.GetTriggers(out var triggers), what);   // a call that succeeded gave its object
        ComCalls.Check(triggers!.GetCount(out int count), what);
        if (count != 1) throw new InvalidOperationException($"the task '{name}' has {count} triggers, not one time trigger");
        ComCalls.Check(triggers.GetItem(1, out var trigger), what);
        ComCalls.Check(trigger!.GetTriggerType(out int type), what);
        if (type != TimeTrigger) throw new InvalidOperationException($"the trigger of the task '{name}' is no time trigger");
        ComCalls.Check(trigger.SetStartBoundary(at.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture)), what);
        ComCalls.Check(trigger.SetEnabled(true), what);
        ComCalls.Check(root.RegisterTaskDefinition(name, definition, Update | DoNotAddPrincipalEntry, default, default, InteractiveToken, default, out _), what);
    }

    public void Start(string name)
    {
        ComCalls.Check(Get(Root(), name).Run(default, out nint running), $"start the task '{name}'");
        if (running != 0) Marshal.Release(running);
    }

    public void Stop(string name) => ComCalls.Check(Get(Root(), name).Stop(0), $"stop the task '{name}'");

    public bool Delete(string name)
    {
        CheckName(name);
        int result = Root().DeleteTask(name, 0);
        if (ComCalls.ErrorCode(result) == FileNotFound) return false;
        ComCalls.Check(result, $"delete the task '{name}'");
        return true;
    }

    private static ITaskFolder Root()
    {
        var service = ComCalls.Create<ITaskService>(TaskScheduler);
        ComCalls.Check(service.Connect(default, default, default, default), "connect to the Task Scheduler");
        ComCalls.Check(service.GetFolder("\\", out var root), "open the Task Scheduler's root folder");
        return root!;   // a call that succeeded gave its object
    }

    private static IRegisteredTask? Find(ITaskFolder root, string name)
    {
        CheckName(name);
        int result = root.GetTask(name, out var task);
        if (ComCalls.ErrorCode(result) == FileNotFound) return null;
        ComCalls.Check(result, $"open the task '{name}'");
        return task;
    }

    private static IRegisteredTask Get(ITaskFolder root, string name) =>
        Find(root, name) ?? throw new System.ComponentModel.Win32Exception(FileNotFound, $"there is no task '{name}'");

    /// <summary>A separator would reach another folder, and the scheduler gives a task with no name one of its own.</summary>
    internal static void CheckName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (name.AsSpan().IndexOfAny('\\', '/') >= 0) throw new ArgumentException($"'{name}' is not a plain task name", nameof(name));
    }
}
