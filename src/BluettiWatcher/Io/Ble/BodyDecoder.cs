namespace BluettiWatcher.Io.Ble;

/// <summary>Decodes one answer's body read from register <paramref name="start"/>.</summary>
internal delegate Dictionary<string, FieldValue> BodyDecoder(int start, ReadOnlySpan<byte> body);
