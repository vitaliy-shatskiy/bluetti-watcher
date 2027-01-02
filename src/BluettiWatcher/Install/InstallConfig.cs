using System.Text.Json;
using BluettiWatcher.Io.Ble;

namespace BluettiWatcher.Install;

/// <summary>What the installation needs from config.json: the wake task's name, and whether the service can read the file at all.</summary>
internal sealed record InstallConfig(string WakeTask, IReadOnlyList<string> Problems)
{
    private const int MaxTaskName = 100;
    private static readonly JsonDocumentOptions WithComments = new() { CommentHandling = JsonCommentHandling.Skip };

    /// <summary>The file of a new installation: every key keeps its default, the page finds the station.</summary>
    public static ReadOnlySpan<byte> Template => """
        {
          // Every key and its default: docs/configuration.md. The service reads this file at start.
          // "mac": "AA:BB:CC:DD:EE:FF" - or find the station on the page
          // "capacityWh": 1024 - optional; known models use their built-in capacity, or set it on the page
        }

        """u8;

    /// <summary>The file as the service reads it; no file is no problem.</summary>
    public static InstallConfig Read(InstallPaths paths, string serviceTask)
    {
        ArgumentNullException.ThrowIfNull(paths);
        string wake = new StationConfig().WakeTaskName;
        if (!File.Exists(paths.Config)) return new(wake, []);
        var problems = new List<string>();
        try
        {
            var config = StationConfig.Load(["--data-dir", paths.Data]);
            using var doc = JsonDocument.Parse(File.ReadAllText(paths.Config), WithComments);
            string[] keys = doc.RootElement.ValueKind == JsonValueKind.Object ? [.. doc.RootElement.EnumerateObject().Select(p => p.Name)] : [];
            if (WrongCase(keys, "mac") is { } mac) problems.Add(Misspelt(mac, "mac", paths));
            else if (!string.IsNullOrWhiteSpace(config.Mac) && !BleAddress.TryParse(config.Mac.Trim(), out _)) problems.Add($"the mac in {paths.Config} is not a Bluetooth address: {config.Mac}");
            if (WrongCase(keys, "wakeTaskName") is { } name) problems.Add(Misspelt(name, "wakeTaskName", paths));
            else if (!string.IsNullOrEmpty(config.WakeTaskName)) wake = config.WakeTaskName;
        }
        catch (JsonException e) { problems.Add($"{paths.Config} cannot be read as JSON (line {(e.LineNumber ?? 0) + 1})"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { problems.Add($"{paths.Config} cannot be used: {FailureText.Of(e)}"); }
        if (NameProblem(wake, serviceTask) is { } refused) problems.Add($"wakeTaskName in {paths.Config}: {refused}");
        return new(wake, problems);
    }

    /// <summary>The service reads the keys case-sensitively and would ignore this one.</summary>
    private static string Misspelt(string key, string right, InstallPaths paths) => $"the key {key} in {paths.Config} must be written exactly \"{right}\"";

    private static string? WrongCase(string[] keys, string right) =>
        keys.Contains(right, StringComparer.Ordinal) ? null : keys.FirstOrDefault(k => string.Equals(k, right, StringComparison.OrdinalIgnoreCase));

    /// <summary>A plain task name, and never the service's own: the wake task would replace the service with a task that does nothing.</summary>
    private static string? NameProblem(string name, string serviceTask)
    {
        if (name.Length > MaxTaskName || !name.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '_' or '-'))
            return $"'{name}' is not 1 to {MaxTaskName} characters of letters, digits, space, '.', '_' and '-'";
        if (name.Trim(' ', '.').Length != name.Length) return $"'{name}' starts or ends with a space or a dot";
        return string.Equals(name, serviceTask, StringComparison.OrdinalIgnoreCase) ? $"'{name}' is the service's own task" : null;
    }
}
