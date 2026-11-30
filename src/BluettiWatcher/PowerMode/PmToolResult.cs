using System.Globalization;

namespace BluettiWatcher.PowerMode;

/// <summary>A tool's answer: exit code (-1 could not start, -2 timed out) and its non-blank lines.</summary>
internal sealed record PmToolResult(int Code, IReadOnlyList<string> Out)
{
    public string LastLine => Out.Count > 0 ? Out[^1] : $"exit {Code.ToString(CultureInfo.InvariantCulture)}";
}
