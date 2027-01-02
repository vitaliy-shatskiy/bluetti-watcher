namespace BluettiWatcher.Install;

/// <summary>A swap that failed; <paramref name="Text"/> says in one line what failed and what runs now.</summary>
internal sealed record SwapFailure(SwapFault Fault, InstallProblem Problem, string Text);
