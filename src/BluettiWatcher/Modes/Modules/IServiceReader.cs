namespace BluettiWatcher.Modes.Modules;

/// <summary>
/// Read-only access to the service manager with the user's own rights (query and enumerate need no elevation). Every
/// change goes through the admin broker, never through this port.
/// </summary>
internal interface IServiceReader
{
    ServiceQuery Query(string name);

    /// <summary>Every Win32 service installed; null when the service manager cannot be read.</summary>
    IReadOnlyList<ServiceInfo>? List();
}
