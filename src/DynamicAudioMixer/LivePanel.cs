using System.Globalization;
using Serilog;
using System.Runtime.Versioning;
using DynamicAudioMixer.Audio;
using MacroDeck.Sdk.FolderViews;
using MacroDeck.Sdk.Ui;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Events;
using MacroDeck.Ui.Model.Nodes;
using MacroDeck.Ui.Model.Patches;
using MacroDeck.Ui.Model.Resources;
using MacroDeck.Ui.Model.Surfaces;
using MacroDeck.Ui.Runtime;

namespace DynamicAudioMixer;

public sealed partial class PluginIntegration : IFolderViewProvider, IUiProvider
{
    private volatile IconUpload? liveUpload;
    private volatile MixerPositions? mixerPositions;
    private static string MixerFolderKey(UiSurface surface)
    {
        try { return surface.Attributes["folderId"].ToString() ?? ""; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return ""; }
    }
    private volatile string? registeredView;

    public string ProviderName => "Dynamic Audio Mixer";

    public IReadOnlyList<UiSurfaceDeclaration> Surfaces { get; } =
    [
        new UiSurfaceDeclaration { Kind = UiSurfaceKinds.Folder, SessionMode = UiSessionModes.Shared }
    ];

    public async Task InitializeAsync(IFolderViewProviderContext context, CancellationToken cancellationToken = default)
    {
        var descriptor = new FolderViewDescriptor("mixer-control", Strings.Mixer.Title(), Strings.Mixer.Description(), HasConfiguration: false);
        var registered = await context.RegisterFolderViewAsync(descriptor, cancellationToken);
        registeredView = registered.FolderViewId;
    }

    public async Task<IUiSession?> CreateSessionAsync(UiSessionRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var surface = request.Surface;
        if (surface.Kind != UiSurfaceKinds.Folder || registeredView is not string id ||
            surface.Attributes[UiFolderSurfaceAttributes.ViewId].GetString() != id)
        {
            return null;
        }

        if (!OperatingSystem.IsWindowsVersionAtLeast(6, 1))
            throw new PlatformNotSupportedException();
        var saved = await filters.ReadAsync(cancellationToken).ConfigureAwait(false);
        var folderKey = MixerFolderKey(surface);
        var theme = MixerOptions.Theme();
        var speakers = theme.ShowStatus && theme.UseStatusIcons && theme.StatusIconSize > 0
            ? await SpeakerIcons.LoadAsync(liveUpload, logger, cancellationToken).ConfigureAwait(false)
            : null;
        cancellationToken.ThrowIfCancellationRequested();
        return new LiveSession(surface, () => liveUpload, filters, theme, speakers,
            () => mixerPositions?.Status(folderKey) ?? MixerVisibility.Unknown, logger,
            saved.Preferences ?? MixerPreferences.DefaultValues());
    }
}

[SupportedOSPlatform("windows6.1")]
internal sealed class LiveSession : IUiSession
{
    private readonly MixerTheme theme;
    private readonly SpeakerIcons? speakers;
    private readonly MixerSettings settings = MixerOptions.Settings();
    private readonly UiState<Page?> page = new(null);
    private readonly CancellationTokenSource stop = new();
    private readonly UiView view;
    private readonly LiveFeed feed;
    private readonly Task loop;

    private readonly ILogger logger;
    private readonly Func<MixerVisibility> positionStatus;
    private bool paused;
    public LiveSession(UiSurface surface, Func<IconUpload?> upload, FilterSource filters,
        MixerTheme theme, SpeakerIcons? speakers, Func<MixerVisibility> checkPosition,
        ILogger logger, MixerPreferences prefs)
    {
        this.logger = logger;
        positionStatus = checkPosition;
        settings = settings with
        {
            ChannelsPerPage = prefs.Channels, HoldSeconds = prefs.Hold, PollMilliseconds = prefs.Poll
        };
        this.speakers = speakers;
        this.theme = theme with { ShowName = prefs.Names, ShowLevelOnDrag = prefs.Drag };
        liveVolume = prefs.Live;
        feed = new LiveFeed(settings, upload, filters, logger);
        controls = Enumerable.Range(0, settings.ChannelsPerPage).Select(_ => new Control()).ToArray();
        preview = controls.Select(_ => new UiState<SliderPreview?>(null)).ToArray();
        view = new UiView(surface, BuildPanel());
        view.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        view.HandlerFaulted += (_, fault) => Faulted?.Invoke(this,
            new UiSessionFaultedEventArgs(fault.Exception.Message, fault.Exception));
        loop = Task.Run(() => UpdateAsync(stop.Token));
    }

    public event EventHandler? Changed;
    public event EventHandler<UiSessionFaultedEventArgs>? Faulted;
    public UiTree BuildTree() => view.Tree;
    public IReadOnlyList<UiPatch> DrainPatches() => view.DrainPatches();
    private readonly Lock gate = new();
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly UiState<bool> notice = new(false);
    private readonly Control[] controls;
    // A null preview level follows the new endpoint's measured percentage until release.
    private readonly record struct SliderPreview(int? Percent, bool Dragging);
    private readonly UiState<SliderPreview?>[] preview;
    private long noticeUntil;
    private int? origin;
    private bool switching;
    private bool busy;
    private bool closed;
    private Request? pending;
    private readonly bool liveVolume;
    private Request? motion;

    public void Dispatch(UiEvent uiEvent)
    {
        lock (gate)
        {
            if (closed || paused) return;
            origin = uiEvent.Revision;
            try { view.Dispatch(uiEvent); }
            finally { origin = null; }
        }
    }

    private void Notify()
    {
        noticeUntil = Environment.TickCount64 + 2300;
        notice.Value = true;
    }

    private void Submit(Request? request)
    {
        if (request is null || switching || busy || closed)
        {
            Notify();
            return;
        }
        motion = null;
        pending = request;
        busy = true;
        if (wake.CurrentCount == 0) wake.Release();
    }

    private void Slide(int i, UiEventData data, bool end)
    {
        if (!controls[i].Dragging && page.Value?.Slots[i]?.Target is null) return;
        if (controls[i].NeedsRelease)
        {
            if (end)
            {
                _ = controls[i].Release(0, Environment.TickCount64, origin);
                preview[i].Value = null;
                if (wake.CurrentCount == 0) wake.Release();
            }
            return;
        }
        if (!data.TryGetDouble(out var v) || !double.IsFinite(v) || v is < 0 or > 1)
        {
            preview[i].Value = null;
            motion = null;
            controls[i].Cancel();
            return;
        }
        int percent = (int)Math.Round(v * 100);
        long now = Environment.TickCount64;
        if (end)
        {
            motion = null;
            var action = controls[i].Release(percent, now, origin);
            if (action is null || busy || switching) preview[i].Value = null;
            else preview[i].Value = new SliderPreview(percent, Dragging: false);
            Submit(action);
        }
        else if (controls[i].Adjust(now, origin) && !switching && !busy)
        {
            preview[i].Value = new SliderPreview(percent, Dragging: true);
            if (liveVolume && !closed)
            {
                // Only keep the newest intermediate level. Release has priority.
                motion = controls[i].DuringDrag(percent, now, origin);
                if (motion is not null && wake.CurrentCount == 0) wake.Release();
            }
        }
    }

    private void NavigateBy(int direction)
    {
        if (page.Value?.Count is not > 1 || busy || switching) return;
        motion = null;
        switching = true;
        for (int i = 0; i < controls.Length; i++)
        {
            controls[i].Show(null, Environment.TickCount64, view.Revision);
            preview[i].Value = null;
        }
        feed.Move(direction);
        if (wake.CurrentCount == 0) wake.Release();
    }

    private void ResetForPause()
    {
        lock (gate)
        {
            paused = true;
            pending = null;
            motion = null;
            switching = false;
            busy = false;
            notice.Value = false;
            page.Value = null;
            for (int i = 0; i < controls.Length; i++)
            {
                controls[i].Cancel();
                controls[i].Show(null, Environment.TickCount64, view.Revision);
                preview[i].Value = null;
            }
        }
    }

    private async Task UpdateAsync(CancellationToken ct)
    {
        Page? previous = null;
        bool writeFailed = false;
        try
        {
            var activity = new MixerActivity(logger);
            await using var readerLifetime = activity.ConfigureAwait(false);
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (activity.ShouldPause(positionStatus()))
                {
                    if (!activity.Paused)
                    {
                        ResetForPause();
                        previous = null;
                        await activity.PauseAsync().ConfigureAwait(false);
                    }
                    await Task.Delay(200, ct).ConfigureAwait(false);
                    continue;
                }
                if (activity.Paused) activity.Resume();
                Request? work;
                bool moving;
                bool intermediate;
                lock (gate)
                {
                    if (closed) return;
                    intermediate = pending is null && motion is not null;
                    work = pending ?? motion;
                    motion = null;
                    pending = null;
                    moving = switching;
                }
                bool outputRejected = false;
                bool warning = false;
                if (work is not null)
                {
                    if (Environment.TickCount64 - work.Created > 1500)
                        warning = true;
                    else
                    {
                        try
                        {
                            ct.ThrowIfCancellationRequested();
                            await activity.Reader.ApplyAsync(work, ct).ConfigureAwait(false);
                            writeFailed = false;
                        }
                        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OutOfMemoryException)
                        {
                            if (ex is MixerOutputChangedException)
                            {
                                outputRejected = true;
                            }
                            else
                            {
                                if (!writeFailed)
                                    logger.Warning("Audio adjustment failed ({ErrorType})", ex.GetType().Name);
                                writeFailed = true;
                                warning = true;
                            }
                        }
                    }
                }

                var next = await feed.SampleAsync(activity.Reader, theme.ShowIcon, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                lock (gate)
                {
                    if (closed) return;
                    paused = false;
                    if (moving) switching = false;
                    if (work is not null && !intermediate) busy = false;
                    bool differentOutput = previous is not null && previous.Output != next.Output;
                    if (differentOutput || outputRejected)
                    {
                        // Do not submit either a queued motion or its final release on another endpoint.
                        motion = pending = null;
                        busy = false;
                        foreach (var control in controls) control.Interrupt();
                    }
                    if (!switching && pending is null)
                    {
                        long now = Environment.TickCount64;
                        if (warning) Notify();
                        else if (now >= noticeUntil && notice.Value) notice.Value = false;
                        if (previous is null || !next.SameAs(previous))
                        {
                            page.Value = next;
                            previous = next;
                        }
                        for (int i = 0; i < controls.Length; i++)
                        {
                            bool changed = controls[i].Show(next.Slots[i]?.Target, now, view.Revision);
                            bool expired = controls[i].Expire(now);
                            if (controls[i].NeedsRelease)
                            {
                                preview[i].Value = new SliderPreview(null, Dragging: true);
                            }
                            else if (outputRejected || differentOutput || changed || expired || (work is not null && !intermediate))
                                preview[i].Value = null;
                            if (changed || expired) motion = null;
                        }
                    }
                }
                await wake.WaitAsync(settings.PollMilliseconds, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.Error("Mixer update loop stopped ({ErrorType})", ex.GetType().Name);
            Faulted?.Invoke(this, new UiSessionFaultedEventArgs(ex.Message, ex));
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (gate)
        {
            if (closed) return;
            closed = true;
            pending = motion = null;
        }
        try
        {
            try { await stop.CancelAsync().ConfigureAwait(false); }
            finally { await loop.ConfigureAwait(false); }
        }
        finally
        {
            try { view.Dispose(); }
            finally { stop.Dispose(); wake.Dispose(); }
        }
    }

    private bool CanTurn() => page.Value is { Count: > 1, Offline: false };

    private string PageMark()
    {
        var p = page.Value;
        if (p is { Offline: true } || notice.Value) return theme.SideWarning;
        return p is { Count: > 1 } && theme.SideShowCount
            ? FormattableString.Invariant($"{p.Number}/{p.Count}") : "";
    }

    private UiButton Navigate(string key, string label, int direction) => new()
    {
        Key = key, Fill = true, Direction = UiComponentDirections.Vertical,
        Justify = theme.SideAlign,
        Background = UiValue.From(() => CanTurn() ? theme.On : theme.Empty),
        Children = [new UiTextRun
        {
            Key = key + "-label", Size = theme.SideArrowSize, Align = theme.SideAlign,
            Text = UiText.Of(label), MaxLines = 1,
            Color = UiValue.From(() => CanTurn() ? theme.Text : theme.Inactive)
        }],
        Events = [UiEventHandler.On(UiComponentEvents.Press, () =>
        {
            if (CanTurn()) NavigateBy(direction);
        })]
    };

    private UiStack BuildPanel() => new()
    {
        Key = "live", Direction = UiComponentDirections.Horizontal, Background = theme.Background,
        Padding = theme.SideLayoutPadding, Gap = theme.SideInset,
        Children =
        [
            new UiStack
            {
                Key = "row", Direction = UiComponentDirections.Horizontal, Fill = true, Gap = theme.Gap,
                Children = Enumerable.Range(0, settings.ChannelsPerPage).Select(Channel).ToArray()
            },
            new UiStack
            {
                Key = "pager", Direction = UiComponentDirections.Vertical,
                MainSize = theme.SideWidth, Gap = theme.SideGap, Padding = theme.SidePadding,
                Children =
                [
                    Navigate("prev", theme.Previous, -1),
                    new UiTextRun
                    {
                        Key = "page-mark", Text = UiText.From(PageMark), MaxLines = 1,
                        Size = theme.SideCountSize, Align = theme.SideAlign,
                        Color = UiValue.From(() => page.Value is { Offline: true } || notice.Value
                            ? theme.SideWarningColor : theme.Inactive)
                    },
                    Navigate("next", theme.Next, 1)
                ]
            }
        ]
    };

    private UiElement Channel(int i)
    {
        string key = "channel-" + i.ToString(CultureInfo.InvariantCulture);
        string accent = theme.Palette[i % theme.Palette.Length];
        Reading? Current() => page.Value?.Slots[i];
        UiText Name()
        {
            var c = Current();
            if (c is null) return theme.EmptyLabel;
            if (theme.ShowLevelOnDrag && preview[i].Value is { Dragging: true })
                return Percent();
            return PanelText.Name(c.Name, c.Held, theme);
        }
        int Level() => preview[i].Value?.Percent ?? Current()?.Percent ?? 0;
        string Percent() => Current() is null ? "" : Level().ToString(CultureInfo.InvariantCulture) + theme.LevelSuffix;
        UiTextRun Caption(string id, double size, Func<UiText> text, string? align = null) => new()
        {
            Key = key + id, Text = UiText.Optional(text), Size = size, Align = align ?? theme.TextAlign, MaxLines = 1,
            Color = UiValue.From(() => Current() is null ? theme.Inactive : theme.Text)
        };
        var nodes = new Dictionary<string, UiElement>(StringComparer.Ordinal);
        // Artwork and captions remain passive.
        if (theme.ShowIcon)
        {
            nodes.Add("icon", new UiButton
            {
                Key = key + "-art", MainSize = theme.IconSize, Fit = theme.Fit, Justify = theme.ButtonAlign,
                Source = UiValue.Optional<UiResource>(() => Current()?.Icon is { } image
                    ? UiValue.Of(image) : UiValue.None<UiResource>()),
                Background = UiValue.From(() => Current() is { Icon: null } ? accent : theme.Background),
                Children = [new UiTextRun { Key = key + "-initial", Size = theme.InitialSize,
                    Color = theme.BadgeText, Align = theme.TextAlign,
                    Text = UiText.From(() => Current() is { Icon: null } c ? c.Initial : "") }]
            });
        }
        if (theme.ShowName) nodes.Add("name", Caption("-name", theme.NameSize, Name, theme.NameAlign));
        bool combined = theme.LevelInStatus && theme.ShowLevel && theme.ShowStatus;
        if (theme.ShowLevel && !combined) nodes.Add("level", Caption("-percent", theme.LevelSize, () => Percent()));
        UiText StatusText()
        {
            var c = Current();
            if (c is null) return theme.EmptyLabel;
            return PanelText.Status(c.Status, combined ? Percent() : null, theme);
        }
        nodes.Add("slider", new UiSlider
        {
            Key = key + "-level", Fill = true, Direction = UiComponentDirections.Vertical,
            Thickness = theme.TrackWidth, Interaction = UiComponentSliderInteractions.Relative,
            Level = UiValue.From(() => Level() / 100d),
            Events =
            [
                UiEventHandler.On(UiComponentEvents.Adjust, data => { Slide(i, data, false); }),
                UiEventHandler.On(UiComponentEvents.Change, data => { Slide(i, data, true); })
            ],
            LevelColor = UiValue.From(() => Current() is null ? theme.Empty : accent)
        });
        if (theme.ShowStatus)
        {
            nodes.Add("status", new UiButton
            {
                Key = key + "-status", MainSize = theme.StatusHeight,
                Direction = speakers is null ? UiComponentDirections.Vertical : UiComponentDirections.Horizontal,
                Align = speakers is null ? UiComponentAlignments.Stretch : UiComponentAlignments.Center,
                Gap = speakers is null ? 0d : theme.StatusIconGap,
                Justify = combined ? theme.CombinedAlign : theme.ButtonAlign,
                Events = [UiEventHandler.On(UiComponentEvents.Press, () =>
                {
                    if (Current()?.Target is null) return;
                    Submit(controls[i].Mute(Environment.TickCount64, origin));
                })],
                Background = UiValue.From(() => Current()?.Status switch
                {
                    SoundState.On => theme.On, SoundState.Mixed => theme.Mixed,
                    SoundState.Muted => theme.Muted, _ => theme.Empty
                }),
                Children = speakers?.Content(key, theme, () => Current()?.Status, Level, Percent, combined)
                    ?? [new UiTextRun
                {
                    Key = key + "-state", MaxLines = 1,
                    Size = theme.StatusSize, Text = UiText.Optional(StatusText),
                    Align = combined ? theme.CombinedAlign : theme.TextAlign,
                    Color = UiValue.From(() => Current() is null ? theme.Inactive : theme.Text)
                }]
            });
        }
        return new UiStack
        {
            Key = key, Direction = UiComponentDirections.Vertical, Fill = true,
            Gap = theme.ChannelGap, Padding = theme.ChannelPadding, Children = theme.ChannelOrder.Where(nodes.ContainsKey).Select(id => nodes[id]).ToArray()
        };
    }
}
