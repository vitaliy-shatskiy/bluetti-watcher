using System.Text.Json.Nodes;

namespace BluettiWatcher.Modes.Broker;

/// <summary>The broker's answer: <paramref name="Ok"/> false carries <paramref name="Error"/>; <paramref name="Value"/> is the read-back.</summary>
internal sealed record BrokerResult(bool Ok, string? Error, JsonNode? Value);
