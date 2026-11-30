namespace BluettiWatcher.Io;

/// <summary>
/// The station the service reads (design.md §4 Station identity): its Bluetooth address and its model. The page's
/// station (<c>station.json</c>, <see cref="StationFile"/>) when one is saved, else config.json's <c>mac</c> and <c>type</c>;
/// every consumer reads it through <see cref="StationConfig.Station"/>. An empty address = none set.
/// </summary>
internal sealed record StationIdentity(string Address, string Model)
{
    /// <summary>
    /// <paramref name="next"/>, saved after this one, is the same station: the model exactly, and the address in any case or
    /// none on this side (a station picked from the cloud account whose address a scan finds later is the same station). One
    /// direction only: a cloud pick that drops an address may be another station of the model, so it is a change.
    /// </summary>
    public bool SameStation(StationIdentity next) =>
        next is not null && string.Equals(Model, next.Model, StringComparison.Ordinal)
        && (Address.Length == 0 || string.Equals(Address, next.Address, StringComparison.OrdinalIgnoreCase));
}
