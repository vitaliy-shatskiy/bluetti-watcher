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
}
