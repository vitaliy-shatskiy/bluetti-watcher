namespace BluettiWatcher.Modes;

/// <summary>
/// A module with resources the machine resets at a reboot (a GPU power limit, a service's running state). A write of one
/// made before the last boot reads different afterwards through no person's hand: the reconciler writes the mode's target
/// again, once, instead of letting it go as changed by hand.
/// </summary>
internal interface IResetByReboot
{
    bool ResetByReboot(string resourceKey);
}
