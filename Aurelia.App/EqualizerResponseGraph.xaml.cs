using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;

namespace Aurelia.App;

internal sealed partial class EqualizerResponseGraph : UserControl
{
    private const double GainLimit = 24;
    private static readonly (double Hz, string Label)[] Frequencies =
        [(20, "20 Hz"), (100, "100"), (1000, "1 k"), (10000, "10 k"), (20000, "20 k")];
    private static readonly int[] GainTicks = [24, 12, 0, -12, -24];
    private EqFrequencyResponse? _response;
    private IReadOnlyList<EqBand> _bands = [];
    private float _preamp;
    private int _selected = -1;
    private int _dragBand = -1;
    private uint _dragPointer;
    private Point _dragOffset;
    private Point _dragStart;
    private bool _dragMoved;

    public EqualizerResponseGraph()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => Draw();
    }

    public event Action<int>? BandSelected;
    public event Action<int, float, float>? BandDragged;
    public event Action<int, EqBand>? BandAdjusted;

    public void ShowResponse(EqFrequencyResponse? response, IReadOnlyList<EqBand> bands, float preamp, int selected)
    {
        _response = response;
        _bands = bands;
        _preamp = preamp;
        _selected = selected;
        Draw();
    }

    private Rect Plot => new(45, 12, Math.Max(0, Chart.ActualWidth - 66), Math.Max(0, Chart.ActualHeight - 36));

    private void ChartSizeChanged(object sender, SizeChangedEventArgs args) => Draw();

    private void Draw()
    {
        Rect plot = Plot;
        if (plot.Width <= 0 || plot.Height <= 0)
        {
            return;
        }

        Axes.Children.Clear();
        foreach (int tick in GainTicks)
        {
            double y = GainY(tick);
            AddLine(plot.Left, y, plot.Right, y, tick == 0 ? AxisStyle.Foreground : Frame.BorderBrush);
            AddLabel(Axes, tick.ToString("+0;−0;0 dB"), 22, y, AxisStyle.Foreground, 10);
        }
        foreach ((double hz, string label) in Frequencies)
        {
            double x = FrequencyX(hz);
            AddLine(x, plot.Top, x, plot.Bottom, Frame.BorderBrush);
            if (hz != 10000 || plot.Width >= 270)
            {
                AddLabel(Axes, label, x, plot.Bottom + 12, AxisStyle.Foreground, 10);
            }
        }

        var points = new PointCollection();
        if (_response is { } response && response.NyquistHz > ParametricEqualizer.MinFrequencyHz)
        {
            double lastX = FrequencyX(Math.Min(response.NyquistHz, ParametricEqualizer.MaxFrequencyHz));
            for (int index = 0; index <= 192; index++)
            {
                double x = plot.Left + (lastX - plot.Left) * index / 192;
                points.Add(new Point(x, GainY(response.GainAt(FrequencyAt(x)) + _preamp)));
            }
        }
        Curve.Points = points;

        Markers.Children.Clear();
        for (int index = 0; index < _bands.Count; index++)
        {
            if (index != _selected)
            {
                DrawMarker(index);
            }
        }
        if (_selected >= 0 && _selected < _bands.Count)
        {
            DrawMarker(_selected);
        }
    }

    private void DrawMarker(int index)
    {
        Point point = BandPosition(_bands[index]);
        int size = index == _selected ? 24 : 18;
        var circle = new Ellipse
        {
            Width = size, Height = size, Fill = Frame.Background, Stroke = Curve.Stroke,
            StrokeThickness = index == _selected ? 2.5 : 1,
        };
        Canvas.SetLeft(circle, point.X - size / 2d);
        Canvas.SetTop(circle, point.Y - size / 2d);
        Markers.Children.Add(circle);
        AddLabel(Markers, (index + 1).ToString(), point.X, point.Y, MarkerStyle.Foreground, 10);
    }

    private void AddLine(double x1, double y1, double x2, double y2, Brush brush) =>
        Axes.Children.Add(new Line { X1 = x1, X2 = x2, Y1 = y1, Y2 = y2, Stroke = brush, StrokeThickness = 1 });

    private static void AddLabel(Canvas canvas, string text, double x, double y, Brush brush, double size)
    {
        var label = new TextBlock { Text = text, Foreground = brush, FontSize = size };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(label, x - label.DesiredSize.Width / 2);
        Canvas.SetTop(label, y - label.DesiredSize.Height / 2);
        canvas.Children.Add(label);
    }

    private Point BandPosition(EqBand band) => new(FrequencyX(band.FrequencyHz), GainY(band.GainDb));
    private double FrequencyX(double hz) => Plot.Left + Math.Log10(hz / ParametricEqualizer.MinFrequencyHz) / 3 * Plot.Width;
    private double FrequencyAt(double x) => ParametricEqualizer.MinFrequencyHz * Math.Pow(10, 3 * Math.Clamp((x - Plot.Left) / Plot.Width, 0, 1));
    private double GainY(double gain) => Plot.Top + (GainLimit - Math.Clamp(gain, -GainLimit, GainLimit)) / (2 * GainLimit) * Plot.Height;

    private void ChartPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        var input = args.GetCurrentPoint(Chart);
        if (!input.Properties.IsLeftButtonPressed || _dragBand >= 0 || Plot.Width <= 0)
        {
            return;
        }

        int chosen = HitBand(input.Position);
        if (chosen < 0)
        {
            return;
        }

        Focus(FocusState.Pointer);
        BandSelected?.Invoke(chosen);
        if (Chart.CapturePointer(args.Pointer))
        {
            Point center = BandPosition(_bands[chosen]);
            _dragOffset = new Point(input.Position.X - center.X, input.Position.Y - center.Y);
            _dragBand = chosen;
            _dragPointer = args.Pointer.PointerId;
            _dragStart = input.Position;
            _dragMoved = false;
        }
        args.Handled = true;
    }

    private int HitBand(Point point)
    {
        double nearest = 15 * 15;
        int hit = -1;
        for (int index = 0; index < _bands.Count; index++)
        {
            double distance = DistanceSquared(BandPosition(_bands[index]), point);
            if (distance < nearest || (distance == nearest && index == _selected))
            {
                hit = index;
                nearest = distance;
            }
        }
        return hit;
    }

    private void GraphKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (_selected < 0 || _selected >= _bands.Count) return;
        var band = _bands[_selected];
        switch (args.Key)
        {
            case VirtualKey.Left: UpdateBand(_selected, band with { FrequencyHz = MathF.Round(band.FrequencyHz / 1.059463f) }); break;
            case VirtualKey.Right: UpdateBand(_selected, band with { FrequencyHz = MathF.Round(band.FrequencyHz * 1.059463f) }); break;
            case VirtualKey.Up: UpdateBand(_selected, band with { GainDb = band.GainDb + 0.5f }); break;
            case VirtualKey.Down: UpdateBand(_selected, band with { GainDb = band.GainDb - 0.5f }); break;
            case (VirtualKey)219: ChangeQ(_selected, -1); break;
            case (VirtualKey)221: ChangeQ(_selected, 1); break;
            default: return;
        }
        args.Handled = true;
    }

    private void ChartPointerWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        var input = args.GetCurrentPoint(Chart);
        int hit = HitBand(input.Position);
        int delta = input.Properties.MouseWheelDelta;
        if (hit < 0 || delta == 0) return;
        BandSelected?.Invoke(hit);
        ChangeQ(hit, Math.Sign(delta));
        args.Handled = true;
    }

    private void ChangeQ(int index, int direction) => UpdateBand(index, _bands[index] with { Q = MathF.Round(_bands[index].Q + direction * 0.1f, 1) });

    private void UpdateBand(int index, EqBand band)
    {
        var adjusted = band with
        {
            FrequencyHz = Math.Clamp(band.FrequencyHz, ParametricEqualizer.MinFrequencyHz, ParametricEqualizer.MaxFrequencyHz),
            GainDb = Math.Clamp(band.GainDb, ParametricEqualizer.MinGainDb, ParametricEqualizer.MaxGainDb),
            Q = Math.Clamp(band.Q, ParametricEqualizer.MinQ, ParametricEqualizer.MaxQ)
        };
        var updated = _bands.ToArray();
        updated[index] = adjusted;
        _bands = updated;
        BandAdjusted?.Invoke(index, adjusted);
    }

    private void ChartPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_dragBand < 0 || args.Pointer.PointerId != _dragPointer || Plot.Width <= 0 || Plot.Height <= 0)
        {
            return;
        }

        Point point = args.GetCurrentPoint(Chart).Position;
        if (_dragMoved || DistanceSquared(point, _dragStart) >= 16)
        {
            _dragMoved = true;
            float frequency = (float)Math.Round(FrequencyAt(point.X - _dragOffset.X));
            float gain = (float)Math.Round(GainLimit - (point.Y - _dragOffset.Y - Plot.Top) / Plot.Height * 2 * GainLimit, 1);
            BandDragged?.Invoke(_dragBand, frequency, Math.Clamp(gain, ParametricEqualizer.MinGainDb, ParametricEqualizer.MaxGainDb));
        }
        args.Handled = true;
    }

    private void ChartPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_dragBand >= 0 && args.Pointer.PointerId == _dragPointer)
        {
            _dragBand = -1;
            Chart.ReleasePointerCapture(args.Pointer);
            args.Handled = true;
        }
    }

    private static double DistanceSquared(Point first, Point second) =>
        (first.X - second.X) * (first.X - second.X) + (first.Y - second.Y) * (first.Y - second.Y);
}
