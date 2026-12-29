using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace DynamicAudioMixer.Audio;

[SupportedOSPlatform("windows")]
internal static class WindowsSessionReader
{
	// Keep COM wrappers on the calling thread and return only plain values.
	public static OutputSnapshot Read()
	{
		using var enumerator = new MMDeviceEnumerator();
		using var output = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
		return Snapshot(output, output.ID);
	}

	internal static OutputSnapshot Snapshot(MMDevice output, string outputId)
	{
		var collection = output.AudioSessionManager.Sessions;
		int count = collection.Count;
		var rows = new List<SessionReading>(count);
		int skipped = 0;
		for (int index = 0; index < count; index++)
		{
			try
			{
				using var session = collection[index];
				var state = session.State;
				if (state == AudioSessionState.AudioSessionStateExpired || session.IsSystemSoundsSession)
				{
					continue;
				}

				int pid = checked((int)session.GetProcessID);
				if (pid == 0)
				{
					continue;
				}

				using var process = Process.GetProcessById(pid);
				var level = session.SimpleAudioVolume;
				if (level is null)
				{
					skipped++;
					continue;
				}

				rows.Add(new SessionReading(
					session.GetSessionInstanceIdentifier, process.ProcessName, pid,
					state == AudioSessionState.AudioSessionStateActive,
					session.AudioMeterInformation?.MasterPeakValue, level.Volume, level.Mute));
			}
			catch (Exception ex) when (ex is COMException or InvalidOperationException
				or ArgumentException or Win32Exception or UnauthorizedAccessException)
			{
				// Sessions and their owning processes may vanish between enumeration and read.
				skipped++;
			}
		}

		return new OutputSnapshot(outputId, rows.AsReadOnly(), skipped);
	}
}
