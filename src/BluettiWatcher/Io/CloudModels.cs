namespace BluettiWatcher.Io;

/// <summary>
/// The cloud account's models for the setup card (POST /api/setup/cloud-devices): each once, in the account's order;
/// <c>State</c> ok, signed-out or failed; <c>Why</c> the failure's reason in English for the log, "" otherwise.
/// </summary>
internal sealed record CloudModels(IReadOnlyList<string> Models, string State, string Why);
