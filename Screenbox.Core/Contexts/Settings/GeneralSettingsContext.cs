using Screenbox.Core.Services;
using Windows.UI.Xaml;

namespace Screenbox.Core.Contexts;

/// <summary>
/// Observable state holder for general application settings, shell appearance, history,
/// instance lifecycle, and catch-all preferences that do not belong to a more specific domain.
/// </summary>
public sealed partial class GeneralSettingsContext : SettingsContextBase<GeneralSettingsContext>
{
    private const string ThemeKey = "General/Theme";
    private const string LanguageKey = "General/Language";
    private const string ShowRecentKey = "General/ShowRecent";
    private const string EnqueueAllInFolderKey = "General/EnqueueAllInFolder";
    private const string MultipleInstancesKey = "Advanced/MultipleInstances";

    public ElementTheme Theme
    {
        get => Get(ThemeKey, ElementTheme.Default);
        set => Set(ThemeKey, value);
    }

    public string Language
    {
        get => Get(LanguageKey, string.Empty);
        set => Set(LanguageKey, value);
    }

    public bool ShowRecent
    {
        get => Get(ShowRecentKey, true);
        set => Set(ShowRecentKey, value);
    }

    /// <summary>Optional Ctrl+Shift letter bindings. Zero leaves the command unassigned.</summary>
    public int GetShortcut(string action) => Get($"Shortcuts/{action}", 0);

    public bool TrySetShortcut(string action, int key)
    {
        if (key != 0 && (key < 'A' || key > 'Z' ||
            FindShortcut(key) is { } existing && existing != action)) return false;
        Set($"Shortcuts/{action}", key, action);
        return true;
    }

    public string? FindShortcut(int key)
    {
        if (key == 0) return null;
        foreach (string action in ShortcutActions)
        {
            if (GetShortcut(action) == key) return action;
        }

        return null;
    }

    public static System.Collections.Generic.IReadOnlyList<string> ShortcutActions { get; } =
        (string[])["PlayPause", "Rewind", "FastForward", "AddBookmark", "LoopA", "LoopB", "ClearLoop"];

    public bool PrivateSession { get; set; }

    public bool ShowContinueWatching
    {
        get => Get("Privacy/ShowContinueWatching", true);
        set => Set("Privacy/ShowContinueWatching", value);
    }

    public bool EnqueueAllFilesInFolder
    {
        get => Get(EnqueueAllInFolderKey, false);
        set => Set(EnqueueAllInFolderKey, value);
    }

    public bool UseMultipleInstances
    {
        get => Get(MultipleInstancesKey, false);
        set => Set(MultipleInstancesKey, value);
    }

    public GeneralSettingsContext(ISettingsStorage storage) : base(storage)
    {
    }
}
