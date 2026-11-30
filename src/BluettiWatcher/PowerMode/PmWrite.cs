namespace BluettiWatcher.PowerMode;

/// <summary>What Write-Flag takes: an empty <see cref="Since"/> = now; <see cref="Until"/> or else <see cref="UntilAt"/>.</summary>
internal sealed class PmWrite
{
    public string Mode { get; set; } = "normal";
    public string Since { get; set; } = "";
    public string Until { get; set; } = "";
    public DateTimeOffset? UntilAt { get; set; }
    public string Source { get; set; } = "";
    public string By { get; set; } = "";
    public string PrevPlan { get; set; } = "";
    public PmReplaced? Replaced { get; set; }
    public PmBattery? Battery { get; set; }
    public double? PrevGpuLimitW { get; set; }
    public double? GpuCapW { get; set; }
}
