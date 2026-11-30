namespace BluettiWatcher;

/// <summary>A text the page shows, with the stable code the page translates it by; <see cref="Args"/> fill the code's {0}, {1}, ...</summary>
internal sealed record PageNote(string Code, string Text, params string[] Args);
