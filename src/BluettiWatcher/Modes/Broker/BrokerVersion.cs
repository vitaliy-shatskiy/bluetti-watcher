using System.Diagnostics;
using BluettiWatcher.Update;

namespace BluettiWatcher.Modes.Broker;

/// <summary>
/// The broker task runs its own copy of the exe (<c>bin\</c> under the broker folder), refreshed only by an elevated
/// step (<c>--broker-update</c>, which the page's button starts, or <c>install.ps1 -Broker -Apply</c>): after an upgrade it can be older than the service. That is never silent: /api/health
/// names the state and the service adds the event <see cref="StaleEvent"/> (a tray notice) at start.
/// </summary>
internal static class BrokerVersion
{
    public const string StaleEvent = "broker-stale";

    /// <summary>The first release whose broker knows <c>--broker-update</c>.</summary>
    private static readonly Version FirstWithUpdate = new(2, 2, 0);

    /// <summary>True when that copy can replace itself; an older one needs the installer.</summary>
    public static bool UpdatesItself(Version broker) => ReleaseManifest.Plain(broker) >= FirstWithUpdate;

    /// <summary><paramref name="broker"/> null = no broker copy installed. Compared on major.minor.build: a revision is the same release.</summary>
    public static BrokerStatus Check(Version own, Version? broker)
    {
        ArgumentNullException.ThrowIfNull(own);
        if (broker is null)
            return new BrokerStatus("missing", null, "the admin broker is not installed: the power modes' admin actions fail until install.ps1 -Broker -Apply runs in an elevated shell");
        Version mine = ReleaseManifest.Plain(own), theirs = ReleaseManifest.Plain(broker);
        if (theirs >= mine) return new BrokerStatus("current", theirs.ToString(), null);
        string step = UpdatesItself(theirs) ? "press \"Update the helper\" in the page's settings" : "run install.ps1 -Broker -Apply in an elevated shell";
        return new BrokerStatus("stale", theirs.ToString(), $"the admin broker is {theirs}, older than the service ({mine}): {step}");
    }

    /// <summary>The file version of the broker's copy; null when there is none or it carries no version.</summary>
    public static Version? Read(BrokerPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string exe = BrokerUpdate.ExeOf(paths);
        if (!File.Exists(exe)) return null;
        var v = FileVersionInfo.GetVersionInfo(exe);
        return v.FileMajorPart + v.FileMinorPart + v.FileBuildPart == 0 ? null : new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart);
    }
}
