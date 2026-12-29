using System.Text.Json;

namespace DynamicAudioMixer;

internal sealed record MixerRules(string Mode, string[] Blocked, string[] Allowed)
{
    public MixerPreferences? Preferences { get; init; }
    public const string Key = "mixer_rules_v1";
    public const string Deny = "deny";
    public const string Allow = "allow";
    public const string Off = "off";
    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

    public static string Name(string text)
    {
        string name = text.Trim();
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? name[..^4].TrimEnd() : name;
    }

    public static string[] Clean(IEnumerable<string> values) =>
        values.Select(Name).Where(n => n.Length > 0).Distinct(Comparer).Order(Comparer).ToArray();

    public static bool TryManual(string text, out string[] additions)
    {
        var tokens = text.Split([';', ',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        additions = Clean(tokens);
        return tokens.All(raw => Name(raw) is { Length: > 0 and <= 255 } n &&
            n is not "." and not ".." && n.IndexOfAny(['\\', '/', ':', '"', '?', '*', '|', '<', '>']) < 0 &&
            !n.Any(char.IsControl));
    }

    public bool Visible(string process) => Mode switch
    {
        Allow => Allowed.Contains(Name(process), Comparer),
        Deny => !Blocked.Contains(Name(process), Comparer),
        Off => true,
        _ => false
    };

    public MixerRules Set(string mode, IEnumerable<string> names)
    {
        var clean = Clean(names);
        return mode switch
        {
            Off => this with { Mode = Off },
            Deny => this with { Mode = Deny, Blocked = clean },
            Allow when clean.Length > 0 => this with { Mode = Allow, Allowed = clean },
            _ => throw new InvalidDataException("Invalid filter mode or empty allowlist.")
        };
    }

    public string Encode() => JsonSerializer.Serialize(this);

    public static MixerRules Decode(string? json, IEnumerable<string> legacy)
    {
        if (string.IsNullOrWhiteSpace(json)) return new(Deny, Clean(legacy), []);
        var saved = JsonSerializer.Deserialize<MixerRules>(json);
        if (saved is null || saved.Mode is not (Off or Deny or Allow) ||
            saved.Blocked is null || saved.Allowed is null ||
            saved.Blocked.Any(string.IsNullOrWhiteSpace) || saved.Allowed.Any(string.IsNullOrWhiteSpace) ||
            (saved.Mode == Allow && saved.Allowed.Length == 0) ||
            saved.Preferences is { Channels: < 1 or > 12 } or { Hold: < 0 or > 3600 } or { Poll: < 100 or > 10000 })
            throw new InvalidDataException("Invalid saved app filter settings.");
        return saved;
    }
}

internal sealed record MixerPreferences(
    int Channels, int Hold, int Poll, bool Live, bool Names, bool Drag)
{
    public static MixerPreferences DefaultValues()
    {
        var settings = MixerOptions.Settings();
        var theme = MixerOptions.Theme();
        return new MixerPreferences(settings.ChannelsPerPage, settings.HoldSeconds, settings.PollMilliseconds,
            false, theme.ShowName, theme.ShowLevelOnDrag);
    }

    public static bool TryNumber(string text, int previous, int min, int max, out int value)
    {
        value = previous;
        if (string.IsNullOrWhiteSpace(text)) return true;
        return int.TryParse(text.Trim(), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
    }
}
