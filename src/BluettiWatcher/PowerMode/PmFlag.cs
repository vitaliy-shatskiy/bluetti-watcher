namespace BluettiWatcher.PowerMode;

/// <summary>A flag as read (Read-PowerModeFlag) or as written (Write-Flag's answer).</summary>
internal sealed class PmFlag
{
    /// <summary>The mode in force now: an eco past its <c>until</c> reads normal.</summary>
    public string Mode { get; set; } = "normal";
    /// <summary>The mode as written.</summary>
    public string Raw { get; set; } = "normal";
    public string Since { get; set; } = "";
    public string RawSince { get; set; } = "";
    public DateTimeOffset? At { get; set; }
    public string Until { get; set; } = "";
    public DateTimeOffset? UntilAt { get; set; }
    public bool Expired { get; set; }
    public string PrevPlan { get; set; } = "";
    public string Source { get; set; } = "manual";
    public string By { get; set; } = "";
    public PmBattery? Battery { get; set; }
    public PmReplaced? Replaced { get; set; }
    public double? PrevGpuLimitW { get; set; }
    public double? GpuCapW { get; set; }

    /// <summary>The flag records a plan or a GPU limit that a direct eco has not put back.</summary>
    public bool Owes => PrevPlan.Length > 0 || PrevGpuLimitW is > 0;

    /// <summary>Switched to normal by hand (<c>off</c>).</summary>
    public bool OffByHand => Raw is "normal" && By is "manual";

    /// <summary>The service's own word: the modes engine or the station wrote it.</summary>
    public bool ByService => By is "station" || Source is "station";

    /// <summary>The same end to the second, a flag's resolution (none on both sides included).</summary>
    public static bool SameEnd(DateTimeOffset? a, DateTimeOffset? b) =>
        a is { } x && b is { } y ? (x - y).Duration() < TimeSpan.FromSeconds(1) : a is null && b is null;

    /// <summary>
    /// The end of a direct eco, one the modes engine has not taken over: an eco with an end that the service did not write
    /// (it marks its own <c>by: station</c>), or the one a station emergency replaced while its debt is still recorded.
    /// </summary>
    public DateTimeOffset? DirectEcoUntil => Raw switch
    {
        "eco" => string.Equals(By, "station", StringComparison.Ordinal) ? null : UntilAt,
        "emergency" => Owes ? Replaced?.UntilAt : null,
        _ => null,
    };
}
