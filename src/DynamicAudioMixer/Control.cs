using DynamicAudioMixer.Audio;

namespace DynamicAudioMixer;

internal sealed record Request(MixerSelection Target, MixerEdit Edit, int Percent, long Created);

internal sealed class Control
{
    private MixerSelection? displayed;
    private MixerSelection? pinned;
    private bool dragging;
    internal bool Dragging => dragging;
    internal bool NeedsRelease { get; private set; }

    internal void Interrupt()
    {
        if (!dragging) return;
        pinned = null;
        NeedsRelease = true;
    }
    private long lastMove;
    private long switchedAt;
    private int revision;

    internal static bool Same(MixerSelection a, MixerSelection? b) => b is not null &&
        a.OutputId == b.OutputId && StringComparer.OrdinalIgnoreCase.Equals(a.Name, b.Name) &&
        a.SameSessions(b.Original);

    // A recycled position cannot take ownership of a drag already in progress.
    internal bool Show(MixerSelection? next, long now, int viewRevision)
    {
        if (displayed is null ? next is null : Same(displayed, next)) return false;
        Interrupt();
        displayed = next;
        switchedAt = now;
        revision = viewRevision;
        pinned = null;
        return true;
    }

    private bool Ready(long now, int? origin) => displayed is not null &&
        (origin is null || origin >= revision) && now - switchedAt >= 400;

    public bool Adjust(long now, int? origin)
    {
        if (NeedsRelease) return false;
        if (!dragging)
        {
            dragging = true;
            pinned = Ready(now, origin) ? displayed : null;
        }
        lastMove = now;
        return pinned is not null;
    }

    internal bool Expire(long now)
    {
        if (!dragging || NeedsRelease || now - lastMove < 5000) return false;
        // A delayed Adjust must not be reinterpreted as a new gesture.
        Interrupt();
        return true;
    }

    internal void Cancel()
    {
        NeedsRelease = false;
        dragging = false;
        pinned = null;
    }

    internal Request? DuringDrag(int percent, long now, int? origin)
    {
        if (!dragging || pinned is not { } selection || percent is < 0 or > 100 ||
            !Ready(now, origin) || !Same(selection, displayed)) return null;
        return new Request(selection, MixerEdit.Volume, percent, now);
    }

    internal Request? Release(int percent, long now, int? origin)
    {
        var selection = pinned;
        Cancel();
        if (selection is null || percent is < 0 or > 100 || !Ready(now, origin) ||
            now - lastMove >= 5000 || !Same(selection, displayed)) return null;
        return new Request(selection, MixerEdit.Volume, percent, now);
    }

    internal Request? Mute(long now, int? origin) => !dragging && Ready(now, origin)
        ? new Request(displayed!, MixerEdit.ToggleMute, 0, now) : null;
}