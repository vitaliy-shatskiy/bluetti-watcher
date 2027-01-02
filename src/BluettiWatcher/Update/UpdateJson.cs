using System.Text.Json.Serialization;

namespace BluettiWatcher.Update;

/// <summary>Source-generated JSON of the update state and of a run's request (NativeAOT: no reflection).</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]   // a file with holes does not parse, it gives no nulls
[JsonSerializable(typeof(UpdateState))]
[JsonSerializable(typeof(UpdateRequest))]
internal sealed partial class UpdateJson : JsonSerializerContext;
