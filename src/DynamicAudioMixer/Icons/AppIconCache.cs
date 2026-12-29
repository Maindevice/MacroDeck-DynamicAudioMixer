namespace DynamicAudioMixer.Icons;

internal readonly record struct IconStamp(long Length, long LastWriteTicks);
internal readonly record struct AppIcon(ReadOnlyMemory<byte> Png, bool Fallback);
internal readonly record struct CacheInfo(int Entries, long Bytes, long Hits, long Loads);

internal interface IIconSource
{
	IconStamp? GetStamp(string path);
	byte[]? Extract(string path);
}

internal sealed class AppIconCache
{
	private sealed record Entry(IconStamp? Stamp, byte[]? Bytes, long Checked, long Usage);
	private readonly Dictionary<string, Entry> entries = new(StringComparer.OrdinalIgnoreCase);
	private readonly Lock gate = new();
	private readonly IIconSource source;
	private readonly TimeProvider time;
	private readonly AppIcon fallback;
	private readonly int capacity;
	private readonly int budget;
	private long bytes;
	private long sequence;
	private long hits;
	private long loads;

	public AppIconCache(IIconSource source, byte[] fallbackPng, TimeProvider? clock = null,
		int capacity = 128, int budget = 8 * 1024 * 1024)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budget);
		this.source = source;
		fallback = new AppIcon(fallbackPng, true);
		time = clock ?? TimeProvider.System;
		this.capacity = capacity;
		this.budget = budget;
	}

	public CacheInfo Statistics
	{
		get
		{
			lock (gate)
			{
				return new CacheInfo(entries.Count, bytes, hits, loads);
			}
		}
	}

	// Resolve on the sampling worker. A UI render never needs to open an executable.
	public AppIcon Get(string? path)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			return fallback;
		}

		lock (gate)
		{
			long now = time.GetTimestamp();
			entries.TryGetValue(path, out var old);
			if (old is not null)
			{
				int seconds = old.Bytes is null ? 60 : 30;
				if (time.GetElapsedTime(old.Checked, now) < TimeSpan.FromSeconds(seconds))
				{
					return Touch(path, old);
				}
			}

			var stamp = source.GetStamp(path);
			if (old?.Bytes is not null && stamp is not null && old.Stamp == stamp)
			{
				return Touch(path, old with { Checked = now });
			}

			if (old is not null)
			{
				Remove(path);
			}

			byte[]? data = null;
			if (stamp is not null)
			{
				loads++;
				data = source.Extract(path);
				if (data is { Length: 0 })
				{
					data = null;
				}
			}

			if (data is not null && data.Length > budget)
			{
				return new AppIcon(data, false);
			}

			int size = data?.Length ?? 0;
			while (entries.Count >= capacity || bytes + size > budget)
			{
				Remove(entries.MinBy(pair => pair.Value.Usage).Key);
			}

			entries.Add(path, new Entry(stamp, data, now, ++sequence));
			bytes += size;
			return data is null ? fallback : new AppIcon(data, false);
		}
	}

	private AppIcon Touch(string key, Entry entry)
	{
		entries[key] = entry with { Usage = ++sequence };
		hits++;
		return entry.Bytes is null ? fallback : new AppIcon(entry.Bytes, false);
	}

	private void Remove(string key)
	{
		bytes -= entries[key].Bytes?.Length ?? 0;
		entries.Remove(key);
	}
}
