using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DynamicAudioMixer.Icons;

[SupportedOSPlatform("windows6.1")]
internal sealed class WindowsAppIcons : IIconSource
{
	private const int Size = 128;
	private readonly AppIconCache cache;

	public WindowsAppIcons()
	{
		cache = new AppIconCache(this, Encode(SystemIcons.Application));
	}

	public CacheInfo Statistics => cache.Statistics;

	public AppIcon Get(int processId, string expectedName) =>
		cache.Get(ExecutablePath(processId, expectedName));

	private static string? ExecutablePath(int pid, string expectedName)
	{
		try
		{
			using var process = Process.GetProcessById(pid);
			if (!string.Equals(process.ProcessName, expectedName, StringComparison.OrdinalIgnoreCase))
			{
				return null;
			}

			var path = process.MainModule?.FileName;
			if (path is null || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))
			{
				return null;
			}

			return path;
		}
		catch (Exception ex) when (Unavailable(ex))
		{
			return null;
		}
	}

	IconStamp? IIconSource.GetStamp(string path)
	{
		try
		{
			var file = new FileInfo(path);
			return file.Exists ? new IconStamp(file.Length, file.LastWriteTimeUtc.Ticks) : null;
		}
		catch (Exception ex) when (Unavailable(ex))
		{
			return null;
		}
	}

	byte[]? IIconSource.Extract(string path)
	{
		try
		{
			using var icon = Icon.ExtractIcon(path, 0, Size);
			return icon is null ? null : Encode(icon);
		}
		catch (Exception ex) when (Unavailable(ex))
		{
			return null;
		}
	}

	private static bool Unavailable(Exception ex) =>
		ex is IOException or UnauthorizedAccessException or InvalidOperationException or
			ArgumentException or ExternalException or NotSupportedException
			or System.Security.SecurityException;

	private static byte[] Encode(Icon icon)
	{
		using var source = icon.ToBitmap();
		using var bitmap = new Bitmap(Size, Size, PixelFormat.Format32bppArgb);
		using (var graphics = Graphics.FromImage(bitmap))
		{
			graphics.CompositingMode = CompositingMode.SourceCopy;
			graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
			graphics.DrawImage(source, new Rectangle(0, 0, Size, Size), 0, 0,
				source.Width, source.Height, GraphicsUnit.Pixel);
		}

		using var png = new MemoryStream();
		bitmap.Save(png, ImageFormat.Png);
		return png.ToArray();
	}
}
