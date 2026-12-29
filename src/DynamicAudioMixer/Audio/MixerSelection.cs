namespace DynamicAudioMixer.Audio;

internal enum MixerEdit { Volume, ToggleMute }

internal sealed record SessionChange(
	string InstanceId, int ProcessId, float? Volume, bool? Muted);

internal sealed record MixerSelection(
	string OutputId, string Name, IReadOnlyList<SessionReading> Original)
{
	// Pin the actual sessions. A slot can be reused as soon as an application exits.
	public static MixerSelection Select(OutputSnapshot snapshot, string processName)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(processName);
		var rows = Matching(snapshot, processName);
		if (rows.Length == 0 || rows.Any(r => string.IsNullOrWhiteSpace(r.InstanceId) || r.ProcessId <= 0)
			|| rows.DistinctBy(r => r.InstanceId, StringComparer.Ordinal).Count() != rows.Length)
		{
			throw new InvalidOperationException("No unique target sessions on this output.");
		}

		return new MixerSelection(snapshot.OutputId, rows[0].ProcessName, rows);
	}

	private static SessionReading[] Matching(OutputSnapshot snapshot, string name) =>
		snapshot.Sessions.Where(r => string.Equals(name, r.ProcessName, StringComparison.OrdinalIgnoreCase)).ToArray();

	public bool SameSessions(IReadOnlyList<SessionReading> rows) =>
		rows.Count == Original.Count &&
		Original.All(o => rows.Any(r => r.ProcessId == o.ProcessId && r.InstanceId == o.InstanceId));

	public SessionChange[] Plan(OutputSnapshot current, MixerEdit command, int percent = 0)
	{
		if (command == MixerEdit.Volume && percent is < 0 or > 100)
		{
			throw new ArgumentOutOfRangeException(nameof(percent));
		}

		var now = Matching(current, Name);
		if (!string.Equals(current.OutputId, OutputId, StringComparison.Ordinal)
			|| !SameSessions(now))
		{
			throw new InvalidOperationException("Output or application sessions changed. Select the target again.");
		}

		// In a mixed group, first mute every member. Only an entirely muted group is unmuted.
		bool mute = now.Any(row => !row.Muted);
		return Original.Select(row => command switch
		{
			MixerEdit.Volume => new SessionChange(row.InstanceId, row.ProcessId, percent / 100f, null),
			MixerEdit.ToggleMute => new SessionChange(row.InstanceId, row.ProcessId, null, mute),
			_ => throw new ArgumentOutOfRangeException(nameof(command))
		}).ToArray();
	}
}
