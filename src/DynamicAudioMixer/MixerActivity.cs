using System.Runtime.Versioning;
using DynamicAudioMixer.Audio;
using MacroDeck.Sdk;
using Serilog;

namespace DynamicAudioMixer;

internal enum MixerVisibility { Unknown, Visible, Away }

internal sealed class MixerPositions(IIntegrationContext context)
{
    private static bool SameId(string? left, string right) =>
        string.Equals(left, right, StringComparison.Ordinal) ||
        (Guid.TryParse(left, out var a) && Guid.TryParse(right, out var b) && a == b);

    public MixerVisibility Status(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return MixerVisibility.Unknown;
        try
        {
            foreach (var client in context.Deck.GetClients())
            {
                if (SameId(client.FolderId, id)) return MixerVisibility.Visible;
            }
            return MixerVisibility.Away;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A missing position snapshot should never leave the user with an empty mixer.
            return MixerVisibility.Unknown;
        }
    }
}

[SupportedOSPlatform("windows6.1")]
internal sealed class MixerActivity(ILogger logger) : IAsyncDisposable
{
    private MixerPollingReader? reader;
    private bool confirmed;
    public bool Paused { get; private set; }
    public MixerPollingReader Reader => reader ??= new MixerPollingReader(logger);

    public bool ShouldPause(MixerVisibility state)
    {
        if (state == MixerVisibility.Visible) confirmed = true;
        return confirmed && state == MixerVisibility.Away;
    }

    public async ValueTask PauseAsync()
    {
        Paused = true;
        await ReleaseAsync().ConfigureAwait(false);
    }

    public void Resume() => Paused = false;

    private async ValueTask ReleaseAsync()
    {
        var old = reader;
        reader = null;
        if (old is not null) await old.DisposeAsync().ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => ReleaseAsync();
}
