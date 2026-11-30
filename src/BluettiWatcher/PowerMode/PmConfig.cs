namespace BluettiWatcher.PowerMode;

internal sealed class PmConfig
{
    public string ReturnPlan { get; set; } = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";   // High performance
    public bool GpuCap { get; set; } = true;
    public List<string> Warn { get; } = [];
}
