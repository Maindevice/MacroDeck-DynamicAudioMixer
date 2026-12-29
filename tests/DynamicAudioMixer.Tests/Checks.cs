using DynamicAudioMixer;
using DynamicAudioMixer.Audio;
using DynamicAudioMixer.Icons;
using Serilog;

// Offline regression checks. No host, Windows audio API, settings writes, or network.
int passed = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException(name);
    Console.WriteLine($"PASS {name}");
    passed++;
}

static bool Rejects<T>(Action work) where T : Exception
{
    try { work(); }
    catch (T) { return true; }
    return false;
}

var a = new SessionReading("s1", "Player", 101, true, 0.3f, 0.4f, false);
var b = a with { InstanceId = "s2", ProcessId = 102, Muted = true };
var output = new OutputSnapshot("A", [a, b]);
var sel = MixerSelection.Select(output, "PLAYER");
var next = output with { OutputId = "B" };
Check(sel.Plan(output, MixerEdit.ToggleMute).All(c => c.Muted == true), "mixed mute");
Check(sel.Plan(output with { Sessions = [a with { Muted = true }, b] },
    MixerEdit.ToggleMute).All(c => c.Muted == false), "group unmute");
Check(sel.Plan(output, MixerEdit.Volume, 50).All(c => c.Volume == 0.5f && c.Muted is null), "volume preserves mute");
Check(Rejects<InvalidOperationException>(() => sel.Plan(next, MixerEdit.Volume, 15)), "reject wrong output");
Check(Rejects<InvalidOperationException>(() => sel.Plan(output with { Sessions = [a] },
    MixerEdit.Volume, 15)), "reject missing session");
Check(Rejects<InvalidOperationException>(() => MixerSelection.Select(output with { Sessions = [a, a] },
    "Player")), "reject ambiguous session");

var control = new Control();
control.Show(sel, 0, 1);
Check(control.Mute(300, 1) is null && control.Mute(410, 0) is null, "slot debounce and stale revision");
Check(control.Adjust(500, 1) && control.DuringDrag(70, 501, 1) is not null, "drag begins");
control.Show(MixerSelection.Select(next, "Player"), 510, 2);
Check(control.NeedsRelease && !control.Adjust(1000, 2) &&
    control.DuringDrag(90, 1001, 2) is null && control.Release(90, 1002, 2) is null, "interrupt on output switch");
Check(control.Adjust(1010, 2) && control.Release(45, 1020, 2) is { Percent: 45, Target.OutputId: "B" },
    "fresh touch after switch");
control.Adjust(1200, 2);
Check(control.Expire(6200) && control.Release(10, 6201, 2) is null, "stale gesture");

var roster = new MixerRoster(TimeSpan.FromSeconds(1));
Check(roster.Update(output, TimeSpan.Zero).Count == 1, "group by process");
var quiet = output with { Sessions = [a with { Active = false, Peak = 0 }] };
Check(roster.Update(quiet, TimeSpan.FromMilliseconds(200)).Single().IsHeld &&
    roster.Update(quiet, TimeSpan.FromSeconds(2)).Count == 0, "hold and expire paused channel");
Check(roster.Update(output, TimeSpan.FromSeconds(3)).Count == 1 &&
    roster.Update(output with { Sessions = [] }, TimeSpan.FromSeconds(3)).Count == 0, "closed channel removed");
var pages = new SidePages();
pages.Update("A", [0, 1, 2, 3, 4], 4, 0);
pages.Update("A", [0, 1, 2, 3, 4], 4, 1);
Check(pages.Index == 1 && pages.Count == 2, "page five channels");
pages.Update("A", [1, 2, 3, 4], 4, 0);
Check(pages.Index == 0 && pages.Count == 1 && pages.Position(4) == 0, "compact after close");

var rules = MixerRules.Decode(null, ["Player.exe"]);
Check(!rules.Visible("player") && rules.Visible("Other"), "case-insensitive deny list");
var allowed = rules.Set(MixerRules.Allow, ["Other.exe"]);
var roundTrip = MixerRules.Decode(allowed.Encode(), []);
Check(roundTrip.Visible("OTHER") && !roundTrip.Visible("Player") &&
    roundTrip.Blocked.Single() == "Player", "allow list preserves deny list");
Check(Rejects<InvalidDataException>(() => MixerRules.Decode(
    (rules with { Preferences = new MixerPreferences(0, 10, 350, true, true, true) }).Encode(), [])),
    "reject damaged preferences");
Check(!MixerRules.TryManual("folder/file.exe", out _), "reject paths");
var defaults = MixerPreferences.DefaultValues();
Check(defaults.Channels is >= 1 and <= 12 && defaults.Poll is >= 100 and <= 10000, "read settings and theme");
var icons = new AppIconCache(new FakeIcons(), [], capacity: 2, budget: 4);
icons.Get("a");
icons.Get("a");
icons.Get("b");
icons.Get("c");
Check(icons.Statistics is { Entries: 2, Hits: 1, Loads: 3, Bytes: 4 }, "icon cache bounds");
using var logger = new LoggerConfiguration().CreateLogger();
var plugin = new PluginIntegration(logger);
Check(plugin.Actions.Count == 0 && plugin.ProviderName == "Dynamic Audio Mixer", "no sample action");
await plugin.ShutdownAsync();
if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
{
    await using var activity = new MixerActivity(logger);
    Check(!activity.ShouldPause(MixerVisibility.Away) && !activity.ShouldPause(MixerVisibility.Visible) &&
        activity.ShouldPause(MixerVisibility.Away) && !activity.ShouldPause(MixerVisibility.Visible),
        "sleep and resume");
}
Console.WriteLine($"Passed {passed} checks.");

internal sealed class FakeIcons : IIconSource
{
    public IconStamp? GetStamp(string path) => new IconStamp(2, 10);
    public byte[]? Extract(string path) => [1, 2];
}
