namespace BluettiWatcher.Io.Ble;

/// <summary>
/// One station model as the native reader polls it: the batched reads for a <see cref="Decision.Reading"/>, the reading's
/// fields (first register and size, for the one-by-one fallback) and the decoder for the whole model's map.
/// </summary>
/// <remarks>
/// <paramref name="HasAcInput"/>: the map has an AC input power field. Without it (EP600, EP760, EP800, EP2000: battery % only) the
/// reading cannot tell mains from battery, so the reader gives none and the cloud fallback answers.
/// <paramref name="HasOutputMode"/>: the map has the station's own output mode; without it the reader derives the mode (<see cref="V1Models.ToReading"/>).
/// </remarks>
internal sealed record BleModel(string Type, int IotVersion, IReadOnlyList<RegisterRange> Plan, IReadOnlyList<RegisterRange> ReadingFields, BodyDecoder Decode,
    bool HasAcInput, bool HasOutputMode);
