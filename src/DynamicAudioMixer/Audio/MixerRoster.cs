using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("DynamicAudioMixer.Tests")]

namespace DynamicAudioMixer.Audio;

internal sealed record SessionReading(
	string InstanceId, string ProcessName, int ProcessId,
	bool Active, float? Peak, float Volume, bool Muted);

internal sealed record OutputSnapshot(
	string OutputId, IReadOnlyList<SessionReading> Sessions, int Skipped = 0);

internal sealed record MixerChannel(
	int Slot, string Name, IReadOnlyList<SessionReading> Sessions,
	bool HasSignal, bool IsHeld)
{
	public bool AllMuted => Sessions.All(s => s.Muted);
	public bool AnyMuted => Sessions.Any(s => s.Muted);
	public float MaxVolume => Sessions.Max(s => s.Volume);
}

// Owned by the sampling loop. A slot is for presentation only, never a control target.
internal sealed class MixerRoster
{
	private sealed record Entry(int Slot, TimeSpan LastRelevant);
	private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
	private readonly Dictionary<string, Entry> entries = new(Names);
	private readonly TimeSpan retention;
	private readonly float threshold;
	private string? outputId;

	public MixerRoster(TimeSpan? retention = null, float threshold = 0.001f)
	{
		this.retention = retention ?? TimeSpan.FromSeconds(30);
		if (this.retention < TimeSpan.Zero)
		{
			throw new ArgumentOutOfRangeException(nameof(retention));
		}

		if (!float.IsFinite(threshold) || threshold is < 0 or > 1)
		{
			throw new ArgumentOutOfRangeException(nameof(threshold));
		}

		this.threshold = threshold;
	}

	private static string Key(string name)
	{
		var trimmed = name.Trim();
		return trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
			? trimmed[..^4] : trimmed;
	}

	// now is elapsed monotonic time, so wall-clock corrections cannot change the timeout.
	public IReadOnlyList<MixerChannel> Update(OutputSnapshot snapshot, TimeSpan now)
	{
		if (!string.Equals(outputId, snapshot.OutputId, StringComparison.Ordinal))
		{
			entries.Clear();
			outputId = snapshot.OutputId;
		}

		var groups = snapshot.Sessions
			.GroupBy(s => Key(s.ProcessName), Names)
			.ToDictionary(g => g.Key, g => g.ToArray(), Names);

		// Missing sessions can no longer be controlled. Never retain dead session IDs.
		foreach (var name in entries.Keys.Where(n => !groups.ContainsKey(n)).ToArray())
		{
			entries.Remove(name);
		}

		var visible = new List<MixerChannel>();
		var additions = new List<(string Name, SessionReading[] Sessions, bool Signal)>();
		foreach (var (name, sessions) in groups)
		{
			bool known = entries.TryGetValue(name, out var entry);
			bool signal = sessions.Any(s => s.Active && s.Peak is float p && p > threshold);
			bool unmeasured = sessions.Any(s => s.Active && s.Peak is null);
			bool recoverable = sessions.Any(s => (s.Active || known) && (s.Muted || s.Volume <= 0));
			bool relevant = signal || unmeasured || recoverable;
			if (entry is null)
			{
				if (relevant)
				{
					additions.Add((name, sessions, signal));
				}

				continue;
			}

			if (relevant)
			{
				entries[name] = entry with { LastRelevant = now };
			}
			else if (now - entry.LastRelevant >= retention)
			{
				entries.Remove(name);
				continue;
			}

			visible.Add(new MixerChannel(entry.Slot, name, sessions, signal, !relevant));
		}

		var occupied = visible.Select(c => c.Slot).ToHashSet();
		int slot = 0;
		foreach (var item in additions.OrderBy(a => a.Name, Names))
		{
			while (!occupied.Add(slot))
			{
				slot++;
			}

			entries.Add(item.Name, new Entry(slot, now));
			visible.Add(new MixerChannel(slot, item.Name, item.Sessions, item.Signal, false));
		}

		visible.Sort((a, b) => a.Slot.CompareTo(b.Slot));
		return visible;
	}
}
