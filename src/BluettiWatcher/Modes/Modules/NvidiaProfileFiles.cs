namespace BluettiWatcher.Modes.Modules;

/// <summary>The configured NVIDIA Profile Inspector path and the policy folder the broker imports <c>.nip</c> files from.</summary>
/// <remarks>Pattern: Adapter.</remarks>
internal sealed class NvidiaProfileFiles(string? inspectorPath, string policyFolder) : INvidiaProfileFiles
{
    public string? InspectorMissing()
    {
        if (string.IsNullOrWhiteSpace(inspectorPath)) return "NVIDIA Profile Inspector is not configured";
        return File.Exists(inspectorPath) ? null : $"NVIDIA Profile Inspector is not at {inspectorPath}";
    }

    public IReadOnlyList<string>? NipFiles()
    {
        try
        {
            return [.. Directory.EnumerateFiles(policyFolder, "*.nip", SearchOption.TopDirectoryOnly)
                .Select(Path.GetFileName).OfType<string>().Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
