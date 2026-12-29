using System.Globalization;
using System.Text.Json;
using DynamicAudioMixer.Audio;
using MacroDeck.Localization;
using MacroDeck.Sdk;
using MacroDeck.Sdk.Actions;
using MacroDeck.Sdk.ConfigFlow;

namespace DynamicAudioMixer;

public sealed partial class PluginIntegration : IConfigFlowProvider
{
    public bool RequiresConfiguration => false;
    public bool AllowsMultipleConfigurations => false;
    public IConfigFlow CreateConfigFlow() => new MixerFilterFlow(filters);
}

// One immutable snapshot per integration initialization. Never write settings on a draft edit.
internal sealed class FilterSource
{
    private volatile Lazy<Task<MixerRules>>? current;

    public void Unbind() => current = null;

    public void Bind(Func<Task<string?>> load)
    {
        current = new Lazy<Task<MixerRules>>(async () =>
            MixerRules.Decode(await load().ConfigureAwait(false), MixerOptions.Settings().ExcludedProcesses));
    }

    public async Task<MixerRules> ReadAsync(CancellationToken ct)
    {
        while (true)
        {
            var source = current ?? throw new InvalidOperationException("The mixer has not been initialized.");
            var value = await source.Value.WaitAsync(ct).ConfigureAwait(false);
            if (ReferenceEquals(source, current)) return value;
        }
    }
}

internal sealed class MixerFilterFlow(FilterSource source) : IConfigFlow
{
    private const string ModeKey = "filter_mode";
    private const string Choose = "choose";
    private const string Edit = "edit";
    private MixerRules saved = new(MixerRules.Deny, [], []);
    private MixerPreferences draft = MixerPreferences.DefaultValues();
    private string mode = MixerRules.Deny;
    private string[] candidates = [];
    private string prefix = "";
    private string Field(int index) => prefix + index.ToString(CultureInfo.InvariantCulture);

    public async Task<ConfigFlowResult> StartAsync(IConfigFlowContext context, CancellationToken cancellationToken)
    {
        saved = await source.ReadAsync(cancellationToken).ConfigureAwait(false);
        draft = saved.Preferences ?? MixerPreferences.DefaultValues();
        return ConfigFlowResult.Step(ModeStep());
    }

    private ConfigFlowStep ModeStep() => new()
    {
        StepId = Choose,
        Title = Strings.Filter.Title(),
        Description = Strings.Filter.Help(),
        Fields =
        [
            ActionParameter.Text("mx_channels", label: Strings.Filter.Channels(),
                placeholder: draft.Channels.ToString(CultureInfo.InvariantCulture)),
            ActionParameter.Text("mx_hold", label: Strings.Filter.Hold(),
                placeholder: draft.Hold.ToString(CultureInfo.InvariantCulture)),
            ActionParameter.Text("mx_poll", label: Strings.Filter.Poll(),
                placeholder: draft.Poll.ToString(CultureInfo.InvariantCulture)),
            ActionParameter.Toggle("mx_live", label: Strings.Filter.Live(), defaultValue: draft.Live),
            ActionParameter.Toggle("mx_names", label: Strings.Filter.Names(), defaultValue: draft.Names),
            ActionParameter.Toggle("mx_drag", label: Strings.Filter.Drag(), defaultValue: draft.Drag),
            ActionParameter.Choice(ModeKey,
            [
                new ActionParameterOption { Value = MixerRules.Deny, Label = Strings.Filter.Deny() },
                new ActionParameterOption { Value = MixerRules.Allow, Label = Strings.Filter.Allow() },
                new ActionParameterOption { Value = MixerRules.Off, Label = Strings.Filter.Off() }
            ], label: Strings.Filter.Mode(), defaultValue: saved.Mode, required: true)
        ]
    };

    private static string[] Candidates(MixerRules current)
    {
        IEnumerable<string> found = [];
        if (OperatingSystem.IsWindows())
        {
            try
            {
                found = WindowsSessionReader.Read().Sessions.Select(s => s.ProcessName).ToArray();
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException or
                InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                // Manual edits and previously saved applications still work when there is no output.
            }
        }
        return MixerRules.Clean(found.Concat(current.Blocked).Concat(current.Allowed));
    }

    private ConfigFlowStep EditStep()
    {
        bool allow = mode == MixerRules.Allow;
        var selected = allow ? saved.Allowed : saved.Blocked;
        var fields = new List<ActionParameter>();
        for (int i = 0; i < candidates.Length; ++i)
        {
            string name = candidates[i];
            fields.Add(ActionParameter.Toggle(Field(i), label: name, defaultValue: selected.Contains(name, MixerRules.Comparer)));
        }
        fields.Add(ActionParameter.Text(prefix + "add", label: Strings.Filter.Add(),
            placeholder: "ExampleApp; Sample Player.exe"));
        return new ConfigFlowStep
        {
            StepId = Edit,
            Title = allow ? Strings.Filter.AllowTitle() : Strings.Filter.DenyTitle(),
            Description = allow ? Strings.Filter.AllowHint() : Strings.Filter.DenyHint(),
            Fields = [.. fields]
        };
    }

    private static string Text(object? value) => value switch
    {
        null => "",
        JsonElement element => element.ToString(),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? ""
    };

    private static bool ReadFlag(IReadOnlyDictionary<string, object?> input, string key, bool fallback)
    {
        string value = Text(input.GetValueOrDefault(key));
        if (value is "1" or "0") return value == "1";
        return bool.TryParse(value, out var flag) ? flag : fallback;
    }

    private ConfigFlowResult Finish(MixerRules rules) =>
        ConfigFlowResult.Complete("Dynamic Audio Mixer", new Dictionary<string, ConfigFlowValue>
        {
            [MixerRules.Key] = ConfigFlowValue.Plain((rules with { Preferences = draft }).Encode())
        });

    public Task<ConfigFlowResult> SubmitAsync(string stepId, IReadOnlyDictionary<string, object?> input,
        IConfigFlowContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Submit(stepId, input));
    }

    private ConfigFlowResult Submit(string stepId, IReadOnlyDictionary<string, object?> input)
    {
        if (stepId == Choose)
        {
            if (!MixerPreferences.TryNumber(Text(input.GetValueOrDefault("mx_channels")), draft.Channels, 1, 12, out int channels))
                return ConfigFlowResult.Error(ModeStep(), Strings.Filter.InvalidChannels());
            if (!MixerPreferences.TryNumber(Text(input.GetValueOrDefault("mx_hold")), draft.Hold, 0, 3600, out int hold))
                return ConfigFlowResult.Error(ModeStep(), Strings.Filter.InvalidHold());
            if (!MixerPreferences.TryNumber(Text(input.GetValueOrDefault("mx_poll")), draft.Poll, 100, 10000, out int poll))
                return ConfigFlowResult.Error(ModeStep(), Strings.Filter.InvalidPoll());
            draft = new MixerPreferences(channels, hold, poll,
                ReadFlag(input, "mx_live", draft.Live),
                ReadFlag(input, "mx_names", draft.Names),
                ReadFlag(input, "mx_drag", draft.Drag));
            mode = Text(input.GetValueOrDefault(ModeKey));
            if (mode == MixerRules.Off) return Finish(saved.Set(mode, []));
            if (mode is not (MixerRules.Deny or MixerRules.Allow))
                return ConfigFlowResult.Error(ModeStep(), Strings.Filter.BadMode());
            candidates = Candidates(saved);
            // Never let the host prefill a recycled row with another application's previous flag.
            prefix = "app_" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)[..12] + "_";
            return ConfigFlowResult.Step(EditStep());
        }
        if (stepId != Edit || prefix.Length == 0)
            return ConfigFlowResult.Error(ModeStep(), Strings.Filter.BadMode());

        var selected = new List<string>();
        var old = mode == MixerRules.Allow ? saved.Allowed : saved.Blocked;
        for (int i = 0; i < candidates.Length; ++i)
        {
            bool enabled = old.Contains(candidates[i], MixerRules.Comparer);
            if (input.TryGetValue(Field(i), out var raw))
            {
                string value = Text(raw);
                if (value is "1" or "0") enabled = value == "1";
                else if (!bool.TryParse(value, out enabled))
                    return ConfigFlowResult.Error(EditStep(), Strings.Filter.BadValue());
            }
            if (enabled) selected.Add(candidates[i]);
        }

        if (!MixerRules.TryManual(Text(input.GetValueOrDefault(prefix + "add")), out var extra))
            return ConfigFlowResult.Error(EditStep(), Strings.Filter.BadName());
        selected.AddRange(extra);
        if (mode == MixerRules.Allow && selected.Count == 0)
            return ConfigFlowResult.Error(EditStep(), Strings.Filter.EmptyAllow());
        return Finish(saved.Set(mode, selected));
    }
}
