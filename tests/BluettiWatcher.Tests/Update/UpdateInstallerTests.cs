using BluettiWatcher.Io;
using BluettiWatcher.Update;

namespace BluettiWatcher.Tests.Update;

public sealed class UpdateInstallerTests
{
    private const string UserSid = "S-1-5-21-1-2-3-1001";
    private const string GroupSid = "S-1-5-32-545";

    [Fact]
    public void CheckScript_IncludesRightsExpression()
    {
        string script = UpdateInstaller.CheckScript("BluettiWatcher");
        Assert.Contains("$sddl = $t.GetSecurityDescriptor(4)", script, StringComparison.Ordinal);
        Assert.Contains(UpdateInstaller.RightsExpression, script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RightsExpression_EvaluatesTaskDacl()
    {
        (string Sddl, string Expected)[] cases =
        [
            ($"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;FA;;;{UserSid})", "rights full"),
            ($"D:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;0x1f019f;;;{UserSid})", "rights full"),
            ($"D:P(A;;GA;;;{UserSid})", "rights full"),
            ($"D:P(A;;0x1f019f;;;{GroupSid})", "rights full"),
            ($"D:P(A;;FR;;;{UserSid})", "rights no"),
            ($"D:P(A;IO;FA;;;{UserSid})", "rights no"),
            ($"D:P(D;;SD;;;{UserSid})(A;;FA;;;{UserSid})", "rights no"),
            ($"D:P(D;;GA;;;{GroupSid})(A;;FA;;;{UserSid})", "rights no"),
            ($"D:P(D;;GW;;;{UserSid})(A;;FA;;;{UserSid})", "rights no"),
            ($"D:P(D;;GR;;;{UserSid})(A;;FA;;;{UserSid})", "rights no"),
            ($"D:P(D;;GX;;;{UserSid})(A;;FA;;;{UserSid})", "rights no"),
            ($"D:P(D;IO;GA;;;{UserSid})(A;;FA;;;{UserSid})", "rights full"),
            ("D:", "rights no"),
            ($"D:P(A;;0x1f019f;;;{UserSid})(D;;SD;;;{GroupSid})", "rights full"),
            ($"D:P(A;;0x120089;;;{UserSid})(A;;0x0D0116;;;{GroupSid})", "rights full"),
        ];

        string joined = string.Join(", ", cases.Select(c => $"'{c.Sddl}'"));
        string script = string.Join("; ",
            "$ErrorActionPreference = 'Stop'",
            $"$mine = @('{UserSid}', '{GroupSid}')",
            $"foreach ($sddl in @({joined})) {{ {UpdateInstaller.RightsExpression} }}");

        var runner = new ProcessRunner();
        var result = await runner.RunAsync("pwsh", ["-NoProfile", "-NonInteractive", "-Command", script], TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.False(result.TimedOut);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(cases.Select(c => c.Expected), result.Lines);
    }
}
