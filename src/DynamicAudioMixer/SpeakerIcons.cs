using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.Versioning;
using MacroDeck.Ui.Components;
using MacroDeck.Ui.Dsl;
using MacroDeck.Ui.Model.Resources;
using Serilog;

namespace DynamicAudioMixer;

internal enum SpeakerMark { Silent, Low, Medium, High, Muted, Mixed }

// Resources are registered once per folder session. A slider change only selects a handle.
internal sealed class SpeakerIcons
{
    private readonly UiResource[] icons;
    private SpeakerIcons(UiResource[] icons) => this.icons = icons;

    internal static SpeakerMark Select(SoundState state, int percent) => state switch
    {
        SoundState.Muted => SpeakerMark.Muted,
        SoundState.Mixed => SpeakerMark.Mixed,
        _ => percent switch
        {
            <= 0 => SpeakerMark.Silent,
            <= 33 => SpeakerMark.Low,
            <= 66 => SpeakerMark.Medium,
            _ => SpeakerMark.High
        }
    };

    [SupportedOSPlatform("windows6.1")]
    private static readonly Lazy<byte[][]> Artwork = new(() =>
        Enum.GetValues<SpeakerMark>().Select(Draw).ToArray());

    [SupportedOSPlatform("windows6.1")]
    internal static async Task<SpeakerIcons?> LoadAsync(IconUpload? upload, ILogger logger, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (upload is null) return null;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            var tasks = Artwork.Value.Select(bytes =>
            {
                string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
                return upload("volume-" + hash[..40], bytes, timeout.Token);
            });
            var result = await Task.WhenAll(tasks).WaitAsync(timeout.Token).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new SpeakerIcons(result);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is not OutOfMemoryException)
        {
            logger.Warning("Speaker icons unavailable ({ErrorType}). Using text labels.", ex.GetType().Name);
            return null;
        }
    }

    // Single-colour outline, rendered large for downscaling. UiImage supplies the theme tint.
    [SupportedOSPlatform("windows6.1")]
    private static byte[] Draw(SpeakerMark mark)
    {
        using var bitmap = new Bitmap(192, 192, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bitmap);
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.ScaleTransform(2, 2);
        using var pen = new Pen(Color.White, 5.6f)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
        };
        float shift = mark switch
        {
            SpeakerMark.Silent => 22, SpeakerMark.Low => 13, SpeakerMark.Medium => 6,
            SpeakerMark.Muted or SpeakerMark.Mixed => 2, _ => 0
        };
        g.TranslateTransform(shift, 0);
        g.DrawPolygon(pen, new PointF[]
        {
            new(6, 35), new(20, 35), new(41, 17), new(41, 79), new(20, 61), new(6, 61)
        });
        if (mark == SpeakerMark.Muted)
        {
            g.DrawLine(pen, 59, 36, 82, 60);
            g.DrawLine(pen, 59, 60, 82, 36);
        }
        else if (mark == SpeakerMark.Mixed)
        {
            g.DrawEllipse(pen, 57, 35, 26, 26);
            g.FillPie(Brushes.White, 57, 35, 26, 26, 90, 180);
        }
        else
        {
            for (int wave = 1; wave <= (int)mark; wave++)
            {
                float radius = 5 + wave * 14;
                g.DrawArc(pen, 41 - radius, 48 - radius, radius * 2, radius * 2, -45, 90);
            }
        }
        using var png = new MemoryStream();
        bitmap.Save(png, ImageFormat.Png);
        return png.ToArray();
    }

    internal IReadOnlyList<UiElement> Content(string key, MixerTheme theme, Func<SoundState?> state,
        Func<int> percent, Func<string> level, bool combined)
    {
        var children = new List<UiElement>
        {
            new UiWhen
            {
                Key = key + "-has-audio", Condition = () => state() is not null,
                Content = () => new UiImage
                {
                    Key = key + "-speaker", Size = theme.StatusIconSize, Tint = theme.Text,
                    Source = UiValue.From(() => icons[(int)Select(state() ?? SoundState.On, percent())])
                }
            }
        };
        UiTextRun Caption() => new()
        {
            Key = key + "-state", MaxLines = 1, Size = theme.StatusSize,
            Align = theme.CombinedAlign,
            Text = UiText.From(() => state() is null ? theme.EmptyLabel : level()),
            Color = UiValue.From(() => state() is null ? theme.Inactive : theme.Text)
        };
        if (combined) children.Add(Caption());
        else children.Add(new UiWhen
        {
            Key = key + "-empty", Condition = () => state() is null, Content = Caption
        });
        return children;
    }
}
