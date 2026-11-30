using System.Text.Json;
using System.Text.Json.Serialization;
using BluettiWatcher.Decision;
using BluettiWatcher.DtekWatcher;

namespace BluettiWatcher;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false, ReadCommentHandling = JsonCommentHandling.Skip, UseStringEnumConverter = true)]
[JsonSerializable(typeof(StationConfig))]
[JsonSerializable(typeof(PowerModeConfig))]
[JsonSerializable(typeof(BluettiWatcher.Modes.ModesConfig))]
[JsonSerializable(typeof(StationState))]
[JsonSerializable(typeof(DtekSnapshot))]
[JsonSerializable(typeof(List<DtekLate>))]
[JsonSerializable(typeof(DtekDay))]
[JsonSerializable(typeof(List<DtekDay>))]
[JsonSerializable(typeof(WakeState))]
internal sealed partial class StationJson : JsonSerializerContext;
