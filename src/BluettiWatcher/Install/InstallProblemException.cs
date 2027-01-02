namespace BluettiWatcher.Install;

/// <summary>A step that failed for a reason known where it failed; the message says in one line what happened.</summary>
internal sealed class InstallProblemException : Exception
{
    public InstallProblemException() : this("the installation failed") { }
    public InstallProblemException(string message) : this(message, null) { }
    public InstallProblemException(string message, Exception? innerException) : base(message, innerException) => Problem = InstallProblem.Failed(message);
    public InstallProblemException(InstallProblem problem, string message, Exception? innerException = null) : base(message, innerException) => Problem = problem;

    public InstallProblem Problem { get; }
}
