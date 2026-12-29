using System.Diagnostics;
using Serilog;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DynamicAudioMixer.Audio;
using DynamicAudioMixer.Icons;
using MacroDeck.Ui.Model.Resources;

namespace DynamicAudioMixer;

internal delegate Task<UiResource> IconUpload(string key, byte[] png, CancellationToken token);

internal enum SoundState { On, Muted, Mixed }

internal sealed record Reading(string Name, string Initial, int Percent, SoundState Status,
    bool Held, UiResource? Icon, MixerSelection? Target)
{
    internal bool Matches(Reading? other) => other is not null &&
        (this with { Target = null }) == (other with { Target = null }) &&
        (Target is null ? other.Target is null : Control.Same(Target, other.Target));
}

internal sealed record Page(string Output, int Number, int Count, bool Empty, bool Offline, Reading?[] Slots)
{
    public bool SameAs(Page other) => Output == other.Output && Number == other.Number &&
        Count == other.Count && Empty == other.Empty && Offline == other.Offline &&
        Slots.Length == other.Slots.Length && Slots.Zip(other.Slots).All(x =>
            x.First is null ? x.Second is null : x.First.Matches(x.Second));
}

[SupportedOSPlatform("windows6.1")]
internal sealed class LiveFeed
{
    private readonly MixerRoster roster;
    private readonly FilterSource filters;
    private readonly MixerSettings settings;
    private readonly Func<IconUpload?> getUpload;
    private readonly Stopwatch elapsed = Stopwatch.StartNew();
    private readonly Dictionary<int, Cached> icons = new();
    private WindowsAppIcons? appIcons;
    private readonly SidePages pages = new();
    private int offset;
    private readonly ILogger logger;
    private bool iconWarning;
    private bool offline;

    private sealed record Cached(int Pid, string Name, UiResource? Image, TimeSpan Retry);

    public LiveFeed(MixerSettings settings, Func<IconUpload?> getUpload, FilterSource filters, ILogger logger)
    {
        this.logger = logger;
        this.settings = settings;
        this.getUpload = getUpload;
        roster = new MixerRoster(TimeSpan.FromSeconds(settings.HoldSeconds));
        this.filters = filters;
    }

    public void Move(int direction) => Interlocked.Add(ref offset, direction);

    private async Task<UiResource?> IconAsync(MixerChannel channel, int position, CancellationToken ct)
    {
        var app = channel.Sessions.OrderByDescending(s => s.Active).ThenBy(s => s.ProcessId).First();
        if (icons.TryGetValue(position, out var cached) && cached.Name == app.ProcessName &&
            cached.Pid == app.ProcessId && cached.Retry > elapsed.Elapsed) return cached.Image;
        var upload = getUpload();
        if (upload is null) return null;
        UiResource? image = null;
        try
        {
            appIcons ??= new WindowsAppIcons();
            var icon = appIcons.Get(app.ProcessId, app.ProcessName);
            if (!icon.Fallback)
            {
                var bytes = icon.Png.ToArray();
                // Keep the same name for identical content in different folder sessions.
                string key = "app-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..40];
                image = await upload(key, bytes, ct).WaitAsync(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            if (!iconWarning) logger.Warning("Icon unavailable ({ErrorType})", ex.GetType().Name);
            iconWarning = true;
        }
        icons[position] = new Cached(app.ProcessId, app.ProcessName, image,
            elapsed.Elapsed + TimeSpan.FromSeconds(image is null ? 10 : 30));
        return image;
    }

    public async Task<Page> SampleAsync(MixerPollingReader reader, bool showIcons, CancellationToken ct)
    {
        int width = settings.ChannelsPerPage;
        var slots = new Reading?[width];
        OutputSnapshot output;
        try
        {
            output = await reader.ReadAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            if (!offline) logger.Warning("Audio output unavailable ({ErrorType})", ex.GetType().Name);
            offline = true;
            return new Page("", 1, 1, true, true, slots);
        }
        offline = false;
        var rules = await filters.ReadAsync(ct).ConfigureAwait(false);
        var visible = output with
        {
            Sessions = output.Sessions.Where(s => rules.Visible(s.ProcessName)).ToArray()
        };
        var channels = roster.Update(visible, elapsed.Elapsed);
        pages.Update(output.OutputId, channels.Select(c => c.Slot).ToArray(), width,
            Interlocked.Exchange(ref offset, 0));
        foreach (var item in channels)
        {
            ct.ThrowIfCancellationRequested();
            int display = pages.Position(item.Slot);
            if (display / width != pages.Index) continue;
            int position = display % width;
            string initial = StringInfo.GetNextTextElement(item.Name).ToUpperInvariant();
            int percent = (int)Math.Round(Math.Clamp(item.MaxVolume, 0f, 1f) * 100d);
            SoundState status = item.AllMuted ? SoundState.Muted :
                item.AnyMuted ? SoundState.Mixed : SoundState.On;
            UiResource? image = showIcons ? await IconAsync(item, position, ct).ConfigureAwait(false) : null;
            MixerSelection? target = null;
            try
            {
                var chosen = MixerSelection.Select(output, item.Sessions[0].ProcessName);
                if (chosen.SameSessions(item.Sessions)) target = chosen;
            }
            catch (InvalidOperationException) { /* ambiguous session identity: display only */ }
            slots[position] = new Reading(item.Name, initial, percent, status, item.IsHeld, image, target);
        }
        // This key differentiates endpoints even if their display names match.
        return new Page(output.OutputId, pages.Index + 1, pages.Count, channels.Count == 0, false, slots);
    }
}

// Only presentation coordinates. Session identity is still checked by Control.
internal sealed class SidePages
{
    private Dictionary<int, int> locations = new();
    private string? output;
    public int Count { get; private set; } = 1;
    public int Index { get; private set; }
    public int Position(int slot) => locations[slot];

    public void Update(string outputId, int[] slots, int width, int delta)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        if (output != outputId)
        {
            output = outputId;
            locations.Clear();
            Index = 0;
            delta = 0;
        }
        Count = Math.Max(1, (slots.Length + width - 1) / width);
        var occupied = new bool[Count * width];
        var next = new Dictionary<int, int>(slots.Length);
        foreach (int slot in slots)
        {
            if (locations.TryGetValue(slot, out int saved) && saved < occupied.Length)
            {
                next.Add(slot, saved);
                occupied[saved] = true;
            }
        }
        int free = 0;
        foreach (int slot in slots)
        {
            if (next.ContainsKey(slot)) continue;
            while (occupied[free]) free++;
            next.Add(slot, free);
            occupied[free] = true;
        }
        locations = next;
        Index = (Math.Min(Index, Count - 1) + delta % Count + Count) % Count;
    }
}
