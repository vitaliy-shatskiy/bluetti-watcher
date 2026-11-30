using System.Globalization;

namespace BluettiWatcher.PowerMode;

/// <summary>Ends a power-mode command with an exit code from any depth (the script's <c>exit</c>).</summary>
internal sealed class PowerModeExitException : Exception
{
    public PowerModeExitException() : this(2) { }

    public PowerModeExitException(string message) : base(message) => Code = 2;

    public PowerModeExitException(string message, Exception innerException) : base(message, innerException) => Code = 2;

    public PowerModeExitException(int code) : base($"exit {code.ToString(CultureInfo.InvariantCulture)}") => Code = code;

    public int Code { get; }
}
