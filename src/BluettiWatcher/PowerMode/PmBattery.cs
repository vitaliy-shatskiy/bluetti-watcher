namespace BluettiWatcher.PowerMode;

/// <summary>The station's reading in the flag.</summary>
internal sealed class PmBattery
{
    public double Soc { get; set; }
    public string At { get; set; } = "";
    public DateTimeOffset? AtAt { get; set; }
    public string Level { get; set; } = "";
    public bool? Mains { get; set; }
    public double? HibernateAt { get; set; }
}
