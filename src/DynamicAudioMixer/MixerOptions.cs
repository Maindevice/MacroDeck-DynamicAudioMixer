using System.Text.Json;
using System.Text.Json.Serialization;

namespace DynamicAudioMixer;

internal sealed record MixerTheme
{
    public required string[] ChannelOrder { get; init; }
    public required string[] Palette { get; init; }
    public required string Background { get; init; }
    public required string Text { get; init; }
    public required string Empty { get; init; }
    public required string Muted { get; init; }
    public required string Mixed { get; init; }
    public required string On { get; init; }
    public required string Inactive { get; init; }
    public required string BadgeText { get; init; }
    public required double SideWidth { get; init; }
    public required double SideLayoutPadding { get; init; }
    public required double SideInset { get; init; }
    public required double SideGap { get; init; }
    public required double SidePadding { get; init; }
    public required double SideArrowSize { get; init; }
    public required double SideCountSize { get; init; }
    public required string SideAlign { get; init; }
    public required bool SideShowCount { get; init; }
    public required string SideWarning { get; init; }
    public required string SideWarningColor { get; init; }
    public required double NameSize { get; init; }
    public required string NameAlign { get; init; }
    public required bool ShowLevelOnDrag { get; init; }
    public required double LevelSize { get; init; }
    public required double InitialSize { get; init; }
    public bool UseStatusIcons { get; init; } = true;
    public double StatusIconSize { get; init; } = 0.06;
    public double StatusIconGap { get; init; } = 0.012;
    public required double StatusSize { get; init; }
    public required bool LevelInStatus { get; init; }
    public required string StatusSeparator { get; init; }
    public required string CombinedAlign { get; init; }
    public required double IconSize { get; init; }
    public required double StatusHeight { get; init; }
    public required double TrackWidth { get; init; }
    public required double ChannelPadding { get; init; }
    public required double Gap { get; init; }
    public required double ChannelGap { get; init; }
    public required string TextAlign { get; init; }
    public required string ButtonAlign { get; init; }
    public required string Fit { get; init; }
    public required bool ShowIcon { get; init; }
    public required bool ShowName { get; init; }
    public required bool ShowLevel { get; init; }
    public required bool ShowStatus { get; init; }
    public required string MutedLabel { get; init; }
    public required string MixedLabel { get; init; }
    public required string OnLabel { get; init; }
    public required string EmptyLabel { get; init; }
    public required string LevelSuffix { get; init; }
    public required string HeldSuffix { get; init; }
    public required string Previous { get; init; }
    public required string Next { get; init; }
}

internal sealed record MixerSettings
{
    public required int ChannelsPerPage { get; init; }
    public required int PollMilliseconds { get; init; }
    public required int HoldSeconds { get; init; }
    public required string[] ExcludedProcesses { get; init; }
}

internal static class MixerOptions
{
    private static readonly JsonSerializerOptions Options = new()
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private static readonly string[] OldThemeFields =
    [
        "HeaderSize", "Padding", "PageButtonWidth", "HeaderHeight", "ShowHeader",
        "CancelledLabel", "FailedLabel",
        "ReadLabel", "NoSound", "Offline", "Starting", "Separator"
    ];

    private static T Load<T>(string file) where T : class
    {
        string json = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, file));
        T? result;
        if (typeof(T) == typeof(MixerTheme))
        {
            // Accept pre-release themes without silently accepting misspellings in active fields.
            var theme = System.Text.Json.Nodes.JsonNode.Parse(json)?.AsObject()
                ?? throw new InvalidDataException(file);
            foreach (string key in OldThemeFields) theme.Remove(key);
            result = theme.Deserialize<T>(Options);
        }
        else result = JsonSerializer.Deserialize<T>(json, Options);
        if (result is null) throw new InvalidDataException(file);
        foreach (var p in typeof(T).GetProperties())
        {
            var value = p.GetValue(result);
            if (value is null || value is double size && (!double.IsFinite(size) || size < 0 || size > 1))
                throw new InvalidDataException(file + " / " + p.Name);
        }
        return result;
    }

    internal static MixerSettings Settings()
    {
        var s = Load<MixerSettings>("mixer.settings.json");
        if (s.ChannelsPerPage is < 1 or > 12 || s.PollMilliseconds is < 100 or > 10000 ||
            s.HoldSeconds is < 0 or > 3600 || s.ExcludedProcesses.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("mixer.settings.json");
        return s;
    }

    internal static MixerTheme Theme()
    {
        var t = Load<MixerTheme>("mixer.theme.json");
        if (t.Palette.Length == 0 || t.Palette.Concat(new[] { t.Background, t.Text, t.Empty, t.Muted,
            t.Mixed, t.On, t.Inactive, t.BadgeText }).Any(c => c is not { Length: 7 } ||
            c[0] != '#' || !c.Skip(1).All(Uri.IsHexDigit)))
            throw new InvalidDataException("mixer.theme.json / #RRGGBB");
        string[] elements = ["icon", "name", "level", "slider", "status"];
        if (t.ChannelOrder.Length != elements.Length || elements.Except(t.ChannelOrder, StringComparer.Ordinal).Any())
            throw new InvalidDataException("mixer.theme.json / ChannelOrder");
        if (t.TextAlign is not ("start" or "center" or "end") ||
            t.ButtonAlign is not ("start" or "center" or "end") || t.Fit is not ("cover" or "contain"))
            throw new InvalidDataException("mixer.theme.json / TextAlign, ButtonAlign, Fit");
        if (t.SideAlign is not ("start" or "center" or "end") ||
            t.SideWidth <= t.SidePadding * 2 || t.SideArrowSize <= 0 || t.SideCountSize <= 0 ||
            t.SideWarningColor.Length != 7 || t.SideWarningColor[0] != '#' ||
            !t.SideWarningColor.Skip(1).All(Uri.IsHexDigit))
            throw new InvalidDataException("mixer.theme.json / SidePager");
        if (t.CombinedAlign is not ("start" or "center" or "end"))
            throw new InvalidDataException("mixer.theme.json / CombinedAlign");
        if (t.NameAlign is not ("start" or "center" or "end"))
            throw new InvalidDataException("mixer.theme.json / NameAlign");
        return t;
    }
}
