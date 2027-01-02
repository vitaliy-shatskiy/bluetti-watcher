using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using BluettiWatcher.PowerMode;
using BluettiWatcher.Update;

namespace BluettiWatcher.Install.Windows;

/// <summary>The disabled task that wakes the PC out of a hibernation in a power cut; its action does nothing.</summary>
/// <remarks>
/// The service, which runs without elevation, sets its time and enables it just before it hibernates the PC, so the user has
/// full control of it: it runs as the user, unelevated, as anything the user could register.
/// </remarks>
internal static class WakeTask
{
    private const int LongestName = 100;
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private static string ConHost => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "conhost.exe");
    /// <summary>A command that ends at once, in a console without a window.</summary>
    private static string NoOp => $"--headless \"{Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe")}\" /d /c exit 0";

    /// <summary>
    /// Registers it and reads it back; null when it is right, else why not, and the wrong one is deleted again. A task of
    /// that name that is not ours is left alone and named. Never throws.
    /// </summary>
    public static string? Register(IScheduledTasks tasks, string name, string userSid)
    {
        if (NameProblem(name) is { } bad) return $"wake task not registered: {bad}";
        try
        {
            if (tasks.Read(name) is { } there)
            {
                if (Foreign(name, there, userSid) is { } foreign) return $"wake task not registered: {foreign}";
                tasks.Delete(name);   // first: nothing of its access list stays
            }
            tasks.Register(name, Xml(userSid), TaskAccess.FullControl(userSid));
        }
        catch (Exception e) when (e is not OperationCanceledException) { return $"{name} not registered: {TaskAccess.Why(e, name)}"; }
        return ReadBackProblem(tasks, name, userSid) is { } wrong
            ? $"{name} was not registered as written (read back: {wrong}); {Undo(tasks, name)}"
            : null;
    }

    /// <summary>Deletes it when it is ours, armed or not; null when it is gone, else why not. Never throws.</summary>
    public static string? Remove(IScheduledTasks tasks, string name, string userSid)
    {
        if (NameProblem(name) is { } bad) return $"{name} not removed: {bad}";
        try
        {
            if (tasks.Read(name) is not { } there) return null;
            if (Foreign(name, there, userSid) is { } foreign) return $"{name} not removed: {foreign}";
            tasks.Delete(name);
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException) { return $"{name} not removed: {TaskAccess.Why(e, name)}"; }
    }

    /// <summary>
    /// Why config.json may not give the wake task this name; null when it may. No folder, wildcard or quote, and never the
    /// service's own task: registering over it would replace the watcher with a command that does nothing.
    /// </summary>
    internal static string? NameProblem(string name)
    {
        if (name.Length is 0 or > LongestName || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not (' ' or '.' or '_' or '-')))
            return $"refused: the wake task name '{name}' is not 1 to {LongestName} characters of letters, digits, space, '.', '_' and '-'";
        if (name[0] is ' ' or '.' || name[^1] is ' ' or '.') return $"refused: the wake task name '{name}' starts or ends with a space or a dot";
        return string.Equals(name, UpdateInstaller.MainTask, StringComparison.OrdinalIgnoreCase) ? $"refused: the wake task name '{name}' is the service's own task" : null;
    }

    internal static string Xml(string userSid) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo><Description>Bluetti Watcher: wakes the PC it hibernated during a power cut, to read the station (the action does nothing)</Description></RegistrationInfo>
          <Triggers><TimeTrigger><StartBoundary>2026-01-01T00:00:00</StartBoundary><Enabled>true</Enabled></TimeTrigger></Triggers>
          <Principals><Principal id="Author"><UserId>{userSid}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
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
          <Actions Context="Author"><Exec><Command>{PowerModeSwitch.XmlEscape(ConHost)}</Command><Arguments>{PowerModeSwitch.XmlEscape(NoOp)}</Arguments></Exec></Actions>
        </Task>
        """;

    /// <summary>
    /// Null when the XML is the task <see cref="Xml"/> describes, disabled, as written or as the scheduler gives it back (the
    /// user as DOMAIN\name, what has its default value left out); else what differs.
    /// </summary>
    internal static string? Problem(string xml, string userSid) =>
        ForeignProblem(xml, userSid) ?? (Text(Parse(xml)?.Element(Ns + "Settings"), "Enabled") is "false" ? null : "not disabled");

    /// <summary>Null when the task is ours, armed or not: the service enables it and sets its time before a hibernation in a cut.</summary>
    internal static string? ForeignProblem(string xml, string userSid)
    {
        if (Parse(xml) is not { } task) return "not the XML of a task";
        return SettingsProblem(task) ?? TriggerProblem(task) ?? PrincipalProblem(task, userSid) ?? ActionProblem(task);
    }

    internal static bool WakesTheComputer(string xml) => Parse(xml) is { } task && Text(task.Element(Ns + "Settings"), "WakeToRun") is "true";

    /// <summary>The time of the task's trigger, an instant whatever offset the scheduler writes it in; null when there is none.</summary>
    internal static DateTimeOffset? TimeOf(string xml) =>
        DateTimeOffset.TryParse(Text(Parse(xml)?.Element(Ns + "Triggers")?.Element(Ns + "TimeTrigger"), "StartBoundary"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var at) ? at : null;

    private static string? SettingsProblem(XElement task)
    {
        var settings = task.Element(Ns + "Settings");
        if (Text(settings, "WakeToRun") is not "true") return "WakeToRun is not true";
        return Text(settings, "StartWhenAvailable") is "" or "false" ? null : "StartWhenAvailable";
    }

    private static string? TriggerProblem(XElement task)
    {
        if (Children(task, "Triggers") is not [var trigger] || trigger.Name != Ns + "TimeTrigger") return "not exactly one TimeTrigger";
        return trigger.Element(Ns + "Repetition") is null ? null : "a repetition";
    }

    private static string? PrincipalProblem(XElement task, string userSid)
    {
        if (Children(task, "Principals") is not [var principal]) return "not one principal";
        string user = Text(principal, "UserId");
        if (!string.Equals(user, userSid, StringComparison.Ordinal) && !string.Equals(user, $"{Environment.UserDomainName}\\{Environment.UserName}", StringComparison.OrdinalIgnoreCase))
            return "another user";
        if (Text(principal, "LogonType") is not "InteractiveToken") return "not an interactive token";
        return Text(principal, "RunLevel") is "" or "LeastPrivilege" ? null : "elevated";
    }

    private static string? ActionProblem(XElement task)
    {
        if (Children(task, "Actions") is not [var action] || action.Name != Ns + "Exec") return "not exactly one Exec action";
        if (!string.Equals(Text(action, "Command").Trim(), ConHost, StringComparison.OrdinalIgnoreCase)) return "another command";
        return string.Equals(Text(action, "Arguments").Trim(), NoOp, StringComparison.OrdinalIgnoreCase) ? null : "other arguments";
    }

    private static XElement? Parse(string xml)
    {
        try { return XDocument.Parse(xml).Root is { } root && root.Name == Ns + "Task" ? root : null; }
        catch (XmlException) { return null; }
    }

    private static XElement[] Children(XElement task, string name) => [.. task.Elements(Ns + name).Elements()];

    /// <summary>"" when it is absent; one given twice joins into a value no check takes.</summary>
    private static string Text(XElement? parent, string name) => parent is null ? "" : string.Concat(parent.Elements(Ns + name).Select(e => e.Value));

    private static string? Foreign(string name, ScheduledTaskInfo task, string userSid) => ForeignProblem(task.Xml, userSid) is { } why
        ? $"a task named '{name}' exists and is not the wake task this installer registers ({why}); it was not touched. Set wakeTaskName in config.json to another name, or remove that task yourself"
        : null;

    private static string? ReadBackProblem(IScheduledTasks tasks, string name, string userSid)
    {
        try
        {
            return tasks.Read(name) is { } back ? Problem(back.Xml, userSid) ?? TaskAccess.Problem(back.Sddl, userSid) : "no task";
        }
        catch (Exception e) when (e is not OperationCanceledException) { return e.Message; }
    }

    private static string Undo(IScheduledTasks tasks, string name)
    {
        try
        {
            tasks.Delete(name);
            return "removed";
        }
        catch (Exception e) when (e is not OperationCanceledException) { return $"it is still there: {TaskAccess.Why(e, name)}"; }
    }
}
