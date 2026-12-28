using Aurelia.Audio;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Aurelia.App;

public sealed record KaraokeFrame(LrcLine Line, TimeSpan Position);

public sealed class KaraokeLinePanel : Panel
{
    private const double LiftPixels = 2.0;
    private const double WordSpacing = 9.0;
    private const double LineSpacing = 4.0;

    public static readonly DependencyProperty FrameProperty = DependencyProperty.Register(
        nameof(Frame), typeof(object), typeof(KaraokeLinePanel), new PropertyMetadata(null, OnVisualPropertyChanged));

    public static readonly DependencyProperty PendingBrushProperty = DependencyProperty.Register(
        nameof(PendingBrush), typeof(Brush), typeof(KaraokeLinePanel), new PropertyMetadata(null, OnVisualPropertyChanged));

    public static readonly DependencyProperty ActiveWordBrushProperty = DependencyProperty.Register(
        nameof(ActiveWordBrush), typeof(Brush), typeof(KaraokeLinePanel), new PropertyMetadata(null, OnVisualPropertyChanged));

    public static readonly DependencyProperty SungBrushProperty = DependencyProperty.Register(
        nameof(SungBrush), typeof(Brush), typeof(KaraokeLinePanel), new PropertyMetadata(null, OnVisualPropertyChanged));

    public static readonly DependencyProperty WordFontSizeProperty = DependencyProperty.Register(
        nameof(WordFontSize), typeof(double), typeof(KaraokeLinePanel), new PropertyMetadata(32.0, OnVisualPropertyChanged));

    private sealed class WordSlot(TextBlock block, TranslateTransform transform, TimeSpan start, TimeSpan end,
        bool trailingSpace, bool lineBreakAfter)
    {
        public TextBlock Block { get; } = block;
        public TranslateTransform Transform { get; } = transform;
        public TimeSpan Start { get; } = start;
        public TimeSpan End { get; } = end;
        public bool TrailingSpace { get; } = trailingSpace;
        public bool LineBreakAfter { get; } = lineBreakAfter;
        public LinearGradientBrush? SweepBrush;
        public GradientStop? StopTrail;
        public GradientStop? StopCrest;
        public GradientStop? StopLead;
        public double CurrentY;
        public int State = -1; // 0 = upcoming, 1 = sweeping, 2 = sung
    }

    private LrcLine? _builtLine;
    private WordSlot[] _slots = [];
    private SolidColorBrush? _dimPendingBrush;
    private Color _lastPendingColor;

    public object? Frame
    {
        get => GetValue(FrameProperty);
        set => SetValue(FrameProperty, value);
    }

    public Brush? PendingBrush
    {
        get => (Brush?)GetValue(PendingBrushProperty);
        set => SetValue(PendingBrushProperty, value);
    }

    public Brush? ActiveWordBrush
    {
        get => (Brush?)GetValue(ActiveWordBrushProperty);
        set => SetValue(ActiveWordBrushProperty, value);
    }

    public Brush? SungBrush
    {
        get => (Brush?)GetValue(SungBrushProperty);
        set => SetValue(SungBrushProperty, value);
    }

    public double WordFontSize
    {
        get => (double)GetValue(WordFontSizeProperty);
        set => SetValue(WordFontSizeProperty, value);
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is KaraokeLinePanel panel)
        {
            panel.ApplyFrame(e.Property != FrameProperty);
        }
    }

    private void ApplyFrame(bool brushesChanged)
    {
        if (Frame is not KaraokeFrame frame)
        {
            if (_builtLine is not null)
            {
                _builtLine = null;
                _slots = [];
                Children.Clear();
            }
            return;
        }

        if (!ReferenceEquals(_builtLine, frame.Line) || brushesChanged)
        {
            RebuildWords(frame.Line);
        }

        UpdateWords(frame.Position);
    }

    private void RebuildWords(LrcLine line)
    {
        _builtLine = line;
        Children.Clear();

        double fontSize = WordFontSize > 0 ? WordFontSize : 32.0;
        var sungBrush = SungBrush ?? PendingBrush;

        if (line.Words.Count == 0)
        {
            var single = new TextBlock
            {
                Text = line.Text,
                FontSize = fontSize,
                FontWeight = FontWeights.Bold,
                TextWrapping = TextWrapping.Wrap,
                Foreground = sungBrush
            };
            Children.Add(single);
            _slots = [];
            return;
        }

        string text = line.Text;
        var words = line.Words;
        var built = new List<WordSlot>(words.Count);
        int cursor = 0;

        for (int i = 0; i < words.Count; i++)
        {
            var w = words[i];
            int tokenStart = w.Index;
            int tokenEnd = Math.Min(text.Length, w.Index + w.Length);

            // Include any leading non-whitespace prefix attached to this word
            if (tokenStart > cursor)
            {
                string gap = text[cursor..tokenStart].Trim();
                if (gap.Length > 0 && built.Count > 0)
                {
                    built[^1].Block.Text += gap;
                }
                else if (gap.Length > 0)
                {
                    tokenStart = cursor;
                }
            }

            if (tokenEnd <= tokenStart) continue;
            string token = text[tokenStart..tokenEnd].Trim();
            cursor = tokenEnd;
            if (token.Length == 0) continue;

            // Append trailing punctuation directly attached without a space (e.g., comma/period)
            if (i + 1 < words.Count && words[i + 1].Index > cursor)
            {
                int nextIdx = words[i + 1].Index;
                int pEnd = cursor;
                while (pEnd < nextIdx && !char.IsWhiteSpace(text[pEnd])) pEnd++;
                if (pEnd > cursor)
                {
                    token += text[cursor..pEnd];
                    cursor = pEnd;
                }
            }
            else if (i + 1 == words.Count && cursor < text.Length)
            {
                string tail = text[cursor..].Trim();
                if (tail.Length > 0) token += tail;
                cursor = text.Length;
            }

            bool trailingSpace = false;
            bool lineBreakAfter = false;
            if (i + 1 < words.Count)
            {
                int nextStart = words[i + 1].Index;
                for (int k = cursor; k < nextStart && k < text.Length; k++)
                {
                    if (text[k] == '\n') lineBreakAfter = true;
                    if (char.IsWhiteSpace(text[k])) trailingSpace = true;
                }
                if (!trailingSpace && cursor > 0 && cursor < text.Length && char.IsWhiteSpace(text[cursor - 1]))
                {
                    trailingSpace = true;
                }
            }

            TimeSpan endTime = w.End ?? (i + 1 < words.Count
                ? words[i + 1].Start
                : w.Start + TimeSpan.FromMilliseconds(450));
            if (endTime <= w.Start)
            {
                endTime = w.Start + TimeSpan.FromMilliseconds(120);
            }

            var transform = new TranslateTransform();
            var block = new TextBlock
            {
                Text = token,
                FontSize = fontSize,
                FontWeight = FontWeights.Bold,
                RenderTransform = transform,
                IsTextSelectionEnabled = false
            };
            Children.Add(block);
            built.Add(new WordSlot(block, transform, w.Start, endTime, trailingSpace, lineBreakAfter));
        }

        _slots = built.ToArray();
    }

    private Brush ResolveDimPendingBrush(out Color pendingColor)
    {
        if (PendingBrush is SolidColorBrush solid)
        {
            Color c = solid.Color;
            // Dim unsung text gently (~42% opacity) so the sweep stands out cleanly
            pendingColor = Color.FromArgb(108, c.R, c.G, c.B);
            if (_dimPendingBrush is null || _lastPendingColor != pendingColor)
            {
                _lastPendingColor = pendingColor;
                _dimPendingBrush = new SolidColorBrush(pendingColor);
            }
            return _dimPendingBrush;
        }
        pendingColor = Color.FromArgb(108, 255, 245, 238);
        return PendingBrush ?? new SolidColorBrush(pendingColor);
    }

    private void UpdateWords(TimeSpan position)
    {
        if (_slots.Length == 0) return;

        Brush dimPending = ResolveDimPendingBrush(out Color pendingColor);
        Brush sungBrush = SungBrush ?? new SolidColorBrush(Color.FromArgb(255, 255, 245, 238));
        Color sungColor = (sungBrush as SolidColorBrush)?.Color ?? Color.FromArgb(255, 255, 245, 238);
        Color accentColor = (ActiveWordBrush as SolidColorBrush)?.Color ?? Color.FromArgb(255, 245, 199, 140);

        for (int i = 0; i < _slots.Length; i++)
        {
            var slot = _slots[i];
            double durationMs = Math.Max(60.0, (slot.End - slot.Start).TotalMilliseconds);
            double progress = (position - slot.Start).TotalMilliseconds / durationMs;

            double targetY;
            if (progress <= 0.0)
            {
                if (slot.State != 0)
                {
                    slot.State = 0;
                    slot.Block.Foreground = dimPending;
                }
                targetY = 0.0;
            }
            else if (progress >= 1.0)
            {
                if (slot.State != 2)
                {
                    slot.State = 2;
                    slot.Block.Foreground = sungBrush;
                }
                targetY = 0.0;
            }
            else
            {
                if (slot.SweepBrush is null)
                {
                    var stop0 = new GradientStop { Offset = 0.0, Color = sungColor };
                    var stopTrail = new GradientStop { Offset = 0.0, Color = accentColor };
                    var stopCrest = new GradientStop { Offset = 0.0, Color = sungColor };
                    var stopLead = new GradientStop { Offset = 0.14, Color = pendingColor };
                    var brush = new LinearGradientBrush
                    {
                        StartPoint = new Point(0, 0.5),
                        EndPoint = new Point(1, 0.5)
                    };
                    brush.GradientStops.Add(stop0);
                    brush.GradientStops.Add(stopTrail);
                    brush.GradientStops.Add(stopCrest);
                    brush.GradientStops.Add(stopLead);
                    slot.SweepBrush = brush;
                    slot.StopTrail = stopTrail;
                    slot.StopCrest = stopCrest;
                    slot.StopLead = stopLead;
                }

                slot.StopTrail!.Offset = Math.Clamp(progress - 0.06, 0.0, 1.0);
                slot.StopCrest!.Offset = Math.Clamp(progress, 0.0, 1.0);
                slot.StopLead!.Offset = Math.Clamp(progress + 0.16, 0.0, 1.0);

                if (slot.State != 1)
                {
                    slot.State = 1;
                    slot.Block.Foreground = slot.SweepBrush;
                }
                targetY = -LiftPixels;
            }

            // Smooth ease toward targetY (-2px lift while sweeping, 0px otherwise)
            double delta = targetY - slot.CurrentY;
            if (Math.Abs(delta) < 0.04)
            {
                slot.CurrentY = targetY;
            }
            else
            {
                slot.CurrentY += delta * 0.28;
            }

            if (Math.Abs(slot.Transform.Y - slot.CurrentY) > 0.01)
            {
                slot.Transform.Y = slot.CurrentY;
            }
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double maxWidth = double.IsInfinity(availableSize.Width) || availableSize.Width <= 0
            ? 800.0
            : availableSize.Width;

        double x = 0;
        double y = 0;
        double lineHeight = 0;
        double maxLineWidth = 0;

        for (int i = 0; i < Children.Count; i++)
        {
            UIElement child = Children[i];
            child.Measure(new Size(maxWidth, double.PositiveInfinity));
            Size desired = child.DesiredSize;
            if (x > 0 && x + desired.Width > maxWidth)
            {
                maxLineWidth = Math.Max(maxLineWidth, x);
                x = 0;
                y += lineHeight + LineSpacing;
                lineHeight = 0;
            }

            double gap = i < _slots.Length ? (_slots[i].TrailingSpace ? WordSpacing : 0.0) : WordSpacing;
            bool forceBreak = i < _slots.Length && _slots[i].LineBreakAfter;
            x += desired.Width;
            maxLineWidth = Math.Max(maxLineWidth, x);
            lineHeight = Math.Max(lineHeight, desired.Height);
            if (forceBreak)
            {
                x = 0;
                y += lineHeight + LineSpacing;
                lineHeight = 0;
            }
            else
            {
                x += gap;
            }
        }

        return new Size(Math.Min(maxWidth, maxLineWidth), y + lineHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double maxWidth = finalSize.Width > 0 ? finalSize.Width : 800.0;
        double x = 0;
        double y = 0;
        double lineHeight = 0;

        for (int i = 0; i < Children.Count; i++)
        {
            UIElement child = Children[i];
            Size desired = child.DesiredSize;
            if (x > 0 && x + desired.Width > maxWidth)
            {
                x = 0;
                y += lineHeight + LineSpacing;
                lineHeight = 0;
            }

            child.Arrange(new Rect(x, y, desired.Width, desired.Height));
            double gap = i < _slots.Length ? (_slots[i].TrailingSpace ? WordSpacing : 0.0) : WordSpacing;
            bool forceBreak = i < _slots.Length && _slots[i].LineBreakAfter;
            x += desired.Width;
            lineHeight = Math.Max(lineHeight, desired.Height);
            if (forceBreak)
            {
                x = 0;
                y += lineHeight + LineSpacing;
                lineHeight = 0;
            }
            else
            {
                x += gap;
            }
        }

        return finalSize;
    }
}
