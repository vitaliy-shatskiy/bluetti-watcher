namespace BluettiWatcher.Install.Windows;

/// <summary>
/// What a shortcut holds. Without an <paramref name="IconPath"/> Windows shows the target's icon; <paramref name="AppId"/>
/// is System.AppUserModel.ID, the id notifications are shown under (<see cref="Tray.Toasts.AppId"/>), null for none.
/// </summary>
internal sealed record Shortcut(string Target, string Arguments = "", string Description = "", string? IconPath = null, int IconIndex = 0, string? AppId = null);
