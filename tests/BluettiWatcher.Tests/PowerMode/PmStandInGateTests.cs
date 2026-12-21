using System.Diagnostics;
using System.Text.RegularExpressions;

namespace BluettiWatcher.Tests.PowerModeScript;

/// <summary>
/// The tool and elevation stand-ins (POWER_MODE_POWERCFG / _SCHTASKS / _NVIDIASMI / _ELEVATED) count only under
/// POWER_MODE_TEST=1 (BW-7): an elevated shell inherits HKCU\Environment, which any process of the user can write, so a
/// stand-in honoured without the flag would run the user's exe elevated. Every reader goes through the one gate.
/// </summary>
public sealed class PmStandInGateTests
{
    private static string RunLib(string command, bool test)
    {
        var psi = new ProcessStartInfo("pwsh", ["-NoProfile", "-NonInteractive", "-Command", $". '{Pm.Lib.Replace("'", "''", StringComparison.Ordinal)}'; {command}"])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.Environment.Remove("POWER_MODE_TEST");
        if (test) psi.Environment["POWER_MODE_TEST"] = "1";
        using var p = Process.Start(psi)!;   // with UseShellExecute false Start returns the process or throws
        string output = p.StandardOutput.ReadToEnd();
        string error = p.StandardError.ReadToEnd();
        p.WaitForExit();
        Assert.True(p.ExitCode == 0, error);
        return output.Trim();
    }

    [Fact]
    public void GetPowerModeStandIn_WithoutPowerModeTest_IsNothing() =>
        Assert.Equal("", RunLib(@"Get-PowerModeStandIn 'D:\stand-in\evil.exe'", test: false));

    [Fact]
    public void GetPowerModeStandIn_UnderPowerModeTest_IsTheStandIn() =>
        Assert.Equal(@"D:\stand-in\evil.exe", RunLib(@"Get-PowerModeStandIn 'D:\stand-in\evil.exe'", test: true));

    [Fact]
    public void FlagScript_EveryStandInRead_GoesThroughTheGate()
    {
        var reads = Regex.Matches(File.ReadAllText(Pm.Lib), @"^.*\$env:POWER_MODE_(POWERCFG|SCHTASKS|NVIDIASMI|ELEVATED)\b.*$", RegexOptions.Multiline);
        Assert.NotEmpty(reads);
        foreach (Match m in reads)
            Assert.Matches(@"Get-PowerModeStandIn \$env:POWER_MODE_", m.Value);
    }

    // Commands.cs reads POWER_MODE_ELEVATED=0 only to refuse (gpu-task): a seam that can only say no needs no gate.
    [Fact]
    public void Switch_EveryStandInRead_GoesThroughStandIn()
    {
        string dir = Path.Join(HookPowerModeTests.FindRepo(), "src", "BluettiWatcher", "PowerMode");
        foreach (string file in Directory.GetFiles(dir, "*.cs"))
            foreach (string line in File.ReadAllLines(file).Where(l => Regex.IsMatch(l, @"\bEnv\(""POWER_MODE_(POWERCFG|SCHTASKS|NVIDIASMI|ELEVATED)""\)")))
                Assert.True(line.Contains("\"0\"", StringComparison.Ordinal) && line.Contains("COULD NOT RUN", StringComparison.Ordinal),
                    $"{Path.GetFileName(file)}: {line.Trim()} reads a stand-in without StandIn()");
    }
}
