using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private static readonly Color[] DefaultVisualizerPalette =
    [
        Color.FromArgb(255, 196, 118, 84),  // warm amber-rose
        Color.FromArgb(255, 134, 72, 168),  // deep plum
        Color.FromArgb(255, 74, 108, 178),  // midnight indigo
        Color.FromArgb(255, 224, 168, 106)  // soft gold
    ];

    private DispatcherQueueTimer? _visualizerTimer;
    private double _visualizerPhase;
    private float _visualizerSmoothLevel;
    private Color[] _visualizerPalette = DefaultVisualizerPalette;
    private bool _visualizerBrushesInitialized;

    private void SetVisualizerActive(bool active)
    {
        if (VisualizerLayer is null) return;
        VisualizerLayer.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        GlobalAmbientArt.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        GlobalVeil.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        UpdatePlayerBarGlass(active);
        if (active)
        {
            EnsureVisualizerBrushes();
            UpdateVisualizerFrame(0.0);
            if (_visualizerTimer is null)
            {
                _visualizerTimer = DispatcherQueue.CreateTimer();
                _visualizerTimer.Interval = TimeSpan.FromMilliseconds(33);
                _visualizerTimer.Tick += (_, _) => UpdateVisualizerFrame(0.033);
            }
            if (!_visualizerTimer.IsRunning)
            {
                _visualizerTimer.Start();
            }
        }
        else
        {
            _visualizerTimer?.Stop();
            _visualizerSmoothLevel = 0f;
        }
    }

    private void UpdatePlayerBarGlass(bool immersive)
    {
        if (PlayerBarContainer is null) return;
        if (immersive)
        {
            bool light = Shell.ActualTheme == ElementTheme.Light;
            PlayerBarContainer.Background = new SolidColorBrush(light
                ? Color.FromArgb(0x52, 0xFF, 0xFD, 0xFB)
                : Color.FromArgb(0x32, 0x14, 0x0F, 0x1E));
            PlayerBarContainer.BorderBrush = new SolidColorBrush(light
                ? Color.FromArgb(0x38, 0x70, 0x61, 0x6D)
                : Color.FromArgb(0x28, 0xFF, 0xF5, 0xEE));
        }
        else
        {
            PlayerBarContainer.Background = GetThemeBrush("AureliaSurfaceBrush");
            PlayerBarContainer.BorderBrush = GetThemeBrush("AureliaBorderBrush");
        }
    }

    private void EnsureVisualizerBrushes()
    {
        if (_visualizerBrushesInitialized) return;
        _visualizerBrushesInitialized = true;
        ApplyVisualizerPalette(_visualizerPalette);
    }

    private void ApplyVisualizerPalette(Color[] palette)
    {
        _visualizerPalette = palette.Length >= 4 ? palette : DefaultVisualizerPalette;
        Ellipse[] orbs = [VisualizerOrb0, VisualizerOrb1, VisualizerOrb2, VisualizerOrb3];
        for (int i = 0; i < orbs.Length; i++)
        {
            if (orbs[i] is null) continue;
            orbs[i].Fill = CreateSoftOrbBrush(_visualizerPalette[i]);
        }
    }

    private static RadialGradientBrush CreateSoftOrbBrush(Color c)
    {
        var brush = new RadialGradientBrush
        {
            Center = new Point(0.5, 0.5),
            GradientOrigin = new Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(185, c.R, c.G, c.B), Offset = 0.0 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(115, c.R, c.G, c.B), Offset = 0.36 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(34, c.R, c.G, c.B), Offset = 0.72 });
        brush.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0, c.R, c.G, c.B), Offset = 1.0 });
        return brush;
    }

    private void UpdateVisualizerFrame(double dt)
    {
        if (_closing || VisualizerLayer is null || VisualizerLayer.Visibility != Visibility.Visible)
        {
            return;
        }

        double width = Shell.ActualWidth;
        double height = Shell.ActualHeight;
        if (width < 100 || height < 100) return;

        float target = _player.AudioLevel;
        float smoothing = target > _visualizerSmoothLevel ? 0.30f : 0.085f;
        _visualizerSmoothLevel += (target - _visualizerSmoothLevel) * smoothing;
        float energy = _visualizerSmoothLevel;

        _visualizerPhase += dt * (0.42 + energy * 1.55);
        double t = _visualizerPhase;

        double baseSize = Math.Clamp(Math.Max(width, height) * 0.62, 420, 920);
        UpdateOrb(VisualizerOrb0, VisualizerTransform0, baseSize * 1.05,
            width * (0.24 + 0.16 * Math.Sin(t * 0.72)),
            height * (0.30 + 0.18 * Math.Cos(t * 0.58)),
            1.0 + energy * 0.42, 0.44 + energy * 0.34);

        UpdateOrb(VisualizerOrb1, VisualizerTransform1, baseSize * 0.96,
            width * (0.74 + 0.16 * Math.Cos(t * 0.64 + 1.4)),
            height * (0.28 + 0.20 * Math.Sin(t * 0.81 + 0.7)),
            0.96 + energy * 0.38, 0.40 + energy * 0.34);

        UpdateOrb(VisualizerOrb2, VisualizerTransform2, baseSize * 1.02,
            width * (0.62 + 0.20 * Math.Sin(t * 0.53 + 2.8)),
            height * (0.74 + 0.16 * Math.Cos(t * 0.69 + 2.1)),
            1.02 + energy * 0.44, 0.42 + energy * 0.32);

        UpdateOrb(VisualizerOrb3, VisualizerTransform3, baseSize * 0.88,
            width * (0.32 + 0.18 * Math.Cos(t * 0.88 + 4.1)),
            height * (0.72 + 0.17 * Math.Sin(t * 0.61 + 3.5)),
            0.94 + energy * 0.36, 0.36 + energy * 0.32);
    }

    private static void UpdateOrb(Ellipse orb, CompositeTransform transform, double size, double cx, double cy, double scale, double opacity)
    {
        if (orb is null || transform is null) return;
        if (Math.Abs(orb.Width - size) > 2)
        {
            orb.Width = size;
            orb.Height = size;
        }
        transform.TranslateX = cx - size * 0.5;
        transform.TranslateY = cy - size * 0.5;
        transform.ScaleX = scale;
        transform.ScaleY = scale;
        orb.Opacity = Math.Clamp(opacity, 0.15, 0.92);
    }

    private async Task UpdateVisualizerPaletteAsync(byte[]? coverBytes, LyricsTrack track)
    {
        if (coverBytes is null || coverBytes.Length == 0)
        {
            if (IsCurrentLyricsTrack(track))
            {
                ApplyVisualizerPalette(DefaultVisualizerPalette);
            }
            return;
        }

        try
        {
            Color[] extracted = await ExtractCoverPaletteAsync(coverBytes);
            if (IsCurrentLyricsTrack(track))
            {
                ApplyVisualizerPalette(extracted);
            }
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            Debug.WriteLine(error);
        }
    }

    private static async Task<Color[]> ExtractCoverPaletteAsync(byte[] coverBytes)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(coverBytes.AsBuffer());
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var transform = new BitmapTransform { ScaledWidth = 16, ScaledHeight = 16, InterpolationMode = BitmapInterpolationMode.Linear };
        var pixelData = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        byte[] pixels = pixelData.DetachPixelData();

        var result = new Color[4];
        for (int q = 0; q < 4; q++)
        {
            int x0 = (q % 2) * 8;
            int y0 = (q / 2) * 8;
            double rSum = 0, gSum = 0, bSum = 0, weightSum = 0;
            for (int y = y0; y < y0 + 8; y++)
            {
                for (int x = x0; x < x0 + 8; x++)
                {
                    int idx = (y * 16 + x) * 4;
                    if (idx + 2 >= pixels.Length) continue;
                    byte b = pixels[idx];
                    byte g = pixels[idx + 1];
                    byte r = pixels[idx + 2];
                    int max = Math.Max(r, Math.Max(g, b));
                    int min = Math.Min(r, Math.Min(g, b));
                    double sat = max == 0 ? 0 : (max - min) / (double)max;
                    double luma = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
                    // Favor colorful mid-tone pixels over pure black/white
                    double weight = 0.25 + sat * 2.5 + (1.0 - Math.Abs(luma - 0.45)) * 0.6;
                    rSum += r * weight;
                    gSum += g * weight;
                    bSum += b * weight;
                    weightSum += weight;
                }
            }
            if (weightSum <= 0.001)
            {
                result[q] = DefaultVisualizerPalette[q];
            }
            else
            {
                result[q] = BoostMoodColor(
                    (byte)Math.Clamp(rSum / weightSum, 0, 255),
                    (byte)Math.Clamp(gSum / weightSum, 0, 255),
                    (byte)Math.Clamp(bSum / weightSum, 0, 255),
                    DefaultVisualizerPalette[q]);
            }
        }
        return result;
    }

    private static Color BoostMoodColor(byte r, byte g, byte b, Color fallback)
    {
        double avg = (r + g + b) / 3.0;
        // Blend slightly toward rich accent if the quadrant is nearly monochrome/black
        double spread = Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
        double dr = avg + (r - avg) * 1.45;
        double dg = avg + (g - avg) * 1.45;
        double db = avg + (b - avg) * 1.45;

        if (spread < 24 || avg < 32)
        {
            dr = dr * 0.62 + fallback.R * 0.38;
            dg = dg * 0.62 + fallback.G * 0.38;
            db = db * 0.62 + fallback.B * 0.38;
        }

        // Ensure enough luminosity to glow nicely behind the dark glass veil
        double peak = Math.Max(dr, Math.Max(dg, db));
        if (peak < 110 && peak > 1)
        {
            double lift = 110.0 / peak;
            dr *= lift;
            dg *= lift;
            db *= lift;
        }

        return Color.FromArgb(255,
            (byte)Math.Clamp(dr, 24, 240),
            (byte)Math.Clamp(dg, 24, 240),
            (byte)Math.Clamp(db, 24, 240));
    }
}
