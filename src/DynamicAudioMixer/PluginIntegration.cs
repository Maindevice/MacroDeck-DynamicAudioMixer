using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using Serilog;

namespace DynamicAudioMixer;

/// <summary>Provides a mixer folder and its configuration, with no standalone button actions.</summary>
public sealed partial class PluginIntegration : IPluginIntegration
{
    private readonly ILogger logger;
    private readonly FilterSource filters = new();

    public PluginIntegration(ILogger logger)
    {
        this.logger = logger.ForContext<PluginIntegration>();
    }

    public IReadOnlyList<IActionDefinition> Actions { get; } = [];

    public Task InitializeAsync(IIntegrationContext context)
    {
        mixerPositions = new MixerPositions(context);
        filters.Bind(async () =>
        {
            var entries = await context.Config.GetEntriesAsync().ConfigureAwait(false);
            if (entries.Count == 0 || entries[0] is not { } entry) return null;
            return await context.Config.GetStringAsync(entry.Id, MixerRules.Key).ConfigureAwait(false);
        });
        liveUpload = async (key, png, ct) =>
            await context.UiResources.RegisterAsync(key, png, "image/png", ct).ConfigureAwait(false);
        return Task.CompletedTask;
    }

    public Task ShutdownAsync()
    {
        liveUpload = null;
        mixerPositions = null;
        filters.Unbind();
        return Task.CompletedTask;
    }
}
