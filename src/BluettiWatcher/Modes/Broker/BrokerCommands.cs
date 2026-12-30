using System.Security.Principal;
using BluettiWatcher.Io;
using BluettiWatcher.Update;
using Microsoft.Win32;

namespace BluettiWatcher.Modes.Broker;

/// <summary>
/// The broker's command-line verbs: <c>--broker</c> (the SYSTEM task's run), <c>--broker-update</c> (its exe replaced by a
/// signed release's, started from that exe itself) and <c>--broker-allow &lt;kind&gt; &lt;name&gt;</c> (an elevated edit of
/// the policy: <c>service</c> a service key name, <c>profile</c> a .nip already in the profiles folder, <c>inspector</c>
/// NVIDIA Profile Inspector's exe under Program Files or the broker folder). All refuse to run without elevation (exit 2).
/// </summary>
internal static class BrokerCommands
{
    /// <summary>An update copies and unpacks at most some 400 MB on one disk.</summary>
    internal static readonly TimeSpan UpdateLimit = TimeSpan.FromMinutes(5);

    private static bool Elevated()
    {
        using var id = WindowsIdentity.GetCurrent();
        return id.IsSystem || new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
    }

    private static BrokerCore NewCore(BrokerPaths paths, IProcessRunner runner) =>
        new(paths, new ScmServiceControl(TimeProvider.System), new SchTasksTaskControl(runner), new NvidiaSmi(runner), new ProfileImporter(runner, TimeProvider.System), TimeProvider.System);

    public static async Task<int> RunBrokerAsync(TextWriter error)
    {
        if (!Elevated()) { await error.WriteLineAsync("Bluetti Watcher: --broker runs only as the SYSTEM broker task"); return 2; }
        var paths = BrokerPaths.Default;
        using var log = new FileLog(paths.Log);
        BrokerUpdate.RemoveOld(paths);
        var runner = new ProcessRunner();
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        return await new BrokerRunner(new WindowsBrokerInbox(paths, TimeProvider.System), NewCore(paths, runner), log.Write).RunAsync(stop.Token);
    }

    public static async Task<int> UpdateAsync(TextWriter output, TextWriter error)
    {
        if (!Elevated()) { await error.WriteLineAsync("Bluetti Watcher: --broker-update replaces the admin broker's exe: it runs elevated"); return 2; }
        // The shell's answer (the machine's registry), never %ProgramFiles%: the environment is the caller's.
        if (OwnPaths(Environment.ProcessPath, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)) is not { } paths)
        {
            await error.WriteLineAsync("Bluetti Watcher: --broker-update runs only from the admin broker's own exe under Program Files");
            return 2;
        }
        using var log = new FileLog(paths.Log);
        using var stop = new CancellationTokenSource(UpdateLimit);
        var update = new BrokerUpdate(paths, new WindowsBrokerInbox(paths, TimeProvider.System).ReadPolicy, ProfileOf,
            () => BrokerVersion.Read(paths) ?? typeof(BrokerCommands).Assembly.GetName().Version ?? new Version(0, 0), UpdateKeys.Trusted);
        int exit = 2;
        string text = "the time was up, nothing changed";
        try { (exit, text) = await update.RunAsync(stop.Token); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { /* exit 2 with the text above: nothing is cancelled once the exe is being replaced */ }
        log.Write($"broker update, exit {exit}: {text}");
        await (exit == 0 ? output : error).WriteLineAsync($"Bluetti Watcher: {text}");
        return exit;
    }

    /// <summary>The broker's folders when <paramref name="exe"/> is its own exe under <paramref name="programFiles"/>; null for any other place.</summary>
    internal static BrokerPaths? OwnPaths(string? exe, string programFiles)
    {
        // The exchange folder has no part in an update.
        var paths = new BrokerPaths(Path.Combine(programFiles, "BluettiWatcher", "broker"), "");
        return Path.IsPathFullyQualified(paths.Root) && string.Equals(exe, BrokerUpdate.ExeOf(paths), StringComparison.OrdinalIgnoreCase) ? paths : null;
    }

    /// <summary>The profile folder of a user, from the machine's own list, which only administrators write; null when it is not there.</summary>
    internal static string? ProfileOf(string sid)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid);
        // Not expanded: a variable in it would be read from the caller's environment.
        return key?.GetValue("ProfileImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string path && Path.IsPathFullyQualified(path) ? path : null;
    }

    public static async Task<int> AllowAsync(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length != 3) { await error.WriteLineAsync("Bluetti Watcher: usage: --broker-allow service|task|profile|inspector <name>"); return 2; }
        if (!Elevated()) { await error.WriteLineAsync("Bluetti Watcher: --broker-allow edits the admin-only policy: run it elevated"); return 2; }
        var paths = BrokerPaths.Default;
        string? problem = Allow(paths, args[1], args[2], out string done);
        await (problem is null ? output.WriteLineAsync(done) : error.WriteLineAsync($"Bluetti Watcher: {problem}"));
        return problem is null ? 0 : 1;
    }

    /// <summary>Adds <paramref name="name"/> to the policy file (written whole, atomically) · the problem, or null when done.</summary>
    internal static string? Allow(BrokerPaths paths, string kind, string name, out string done)
    {
        done = "";
        if (!File.Exists(paths.Policy)) return $"no policy at {paths.Policy}: install.ps1 -Broker -Apply (elevated) writes it";
        var policy = BrokerPolicy.Parse(File.ReadAllText(paths.Policy), out string error);
        if (policy is null) return $"the policy {paths.Policy} is not valid ({error}); it was not changed";
        if (Allowed(policy, paths, kind, name, out var next) is { } refused) return refused;
        string tmp = paths.Policy + ".tmp";
        File.WriteAllText(tmp, next.ToJson());
        // A file an elevated admin writes may be owned by that user, whose implicit rights the broker refuses: Administrators own it.
        var info = new FileInfo(tmp);
        var security = info.GetAccessControl();
        security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        info.SetAccessControl(security);
        File.Move(tmp, paths.Policy, overwrite: true);
        done = $"allowed {kind} {name} in {paths.Policy}";
        return null;
    }

    /// <summary><paramref name="policy"/> with <paramref name="name"/> allowed as <paramref name="kind"/> · the problem, or null.</summary>
    private static string? Allowed(BrokerPolicy policy, BrokerPaths paths, string kind, string name, out BrokerPolicy next)
    {
        next = policy;
        switch (kind)
        {
            case "service":
                if (!RegexTimeout.Matches(BrokerPolicy.ServiceNamePattern(), name)) return $"'{name}' is not a service key name";
                next = policy.AllowsService(name) ? policy : policy with { Services = [.. policy.Services, name] };
                return null;
            case "task":
                if (!RegexTimeout.Matches(BrokerPolicy.TaskNamePattern(), name)) return $"'{name}' is not a scheduled task's full name";
                next = policy.ListedTask(name) is not null ? policy : policy with { Tasks = [.. policy.Tasks, name] };
                return null;
            case "profile":
                return AllowedProfile(policy, paths, name, out next);
            case "inspector":
                if (!BrokerCore.AdminOnlyLocation(name, paths) || !File.Exists(name)) return $"'{name}' is not an existing exe under Program Files or {paths.Root}";
                next = policy with { ProfileInspector = Path.GetFullPath(name) };
                return null;
            default:
                return $"unknown kind '{kind}': service, task, profile or inspector";
        }
    }

    /// <summary>A .nip file already in the profiles folder allowed · the problem, or null.</summary>
    private static string? AllowedProfile(BrokerPolicy policy, BrokerPaths paths, string name, out BrokerPolicy next)
    {
        next = policy;
        if (!RegexTimeout.Matches(BrokerPolicy.ProfileNamePattern(), name)) return $"'{name}' is not a .nip file name";
        if (!File.Exists(Path.Combine(paths.Profiles, name))) return $"put {name} into {paths.Profiles} first";
        next = policy.AllowsProfile(name) ? policy : policy with { Profiles = [.. policy.Profiles, name] };
        return null;
    }
}
