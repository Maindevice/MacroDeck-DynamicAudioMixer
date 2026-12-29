using MacroDeck.Localization;
using MacroDeck.Ui.Dsl;

namespace DynamicAudioMixer;

// UI sessions can be shared. Keep the language choice with the host.
// A literal in the theme overrides the catalog, including an intentionally empty label.
internal static class PanelText
{
    private const string Auto = "@auto";

    internal static UiText Name(string name, bool held, MixerTheme theme)
    {
        if (!held) return name;
        if (theme.HeldSuffix == Auto) return Strings.Panel.Held(name);
        return name + theme.HeldSuffix;
    }

    internal static UiText Status(SoundState state, string? level, MixerTheme theme)
    {
        LocalizedText label = state switch
        {
            SoundState.On => Label(theme.OnLabel, Strings.Panel.On()),
            SoundState.Muted => Label(theme.MutedLabel, Strings.Panel.Muted()),
            SoundState.Mixed => Label(theme.MixedLabel, Strings.Panel.Mixed()),
            _ => theme.EmptyLabel
        };
        if (level is null) return label;
        if (!label.IsLocalized && string.IsNullOrWhiteSpace(label.Literal)) return level;
        return Strings.Panel.LevelAndStatus(level, theme.StatusSeparator, label);
    }

    private static LocalizedText Label(string value, LocalizedString fallback) =>
        value == Auto ? LocalizedText.FromLocalized(fallback) : LocalizedText.FromLiteral(value);
}
