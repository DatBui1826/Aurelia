using Aurelia.Audio;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace Aurelia.App;

public sealed record KaraokeFrame(LrcLine Line, TimeSpan Position);

public static class KaraokeText
{
    public static readonly DependencyProperty FrameProperty = DependencyProperty.RegisterAttached(
        "Frame", typeof(object), typeof(KaraokeText), new PropertyMetadata(null, Changed));

    public static readonly DependencyProperty PendingBrushProperty = DependencyProperty.RegisterAttached(
        "PendingBrush", typeof(Brush), typeof(KaraokeText), new PropertyMetadata(null, Changed));

    public static readonly DependencyProperty ActiveWordBrushProperty = DependencyProperty.RegisterAttached(
        "ActiveWordBrush", typeof(Brush), typeof(KaraokeText), new PropertyMetadata(null, Changed));

    public static object GetFrame(DependencyObject element) => element.GetValue(FrameProperty);
    public static void SetFrame(DependencyObject element, object value) => element.SetValue(FrameProperty, value);
    public static Brush GetPendingBrush(DependencyObject element) => (Brush)element.GetValue(PendingBrushProperty);
    public static void SetPendingBrush(DependencyObject element, Brush value) => element.SetValue(PendingBrushProperty, value);
    public static Brush GetActiveWordBrush(DependencyObject element) => (Brush)element.GetValue(ActiveWordBrushProperty);
    public static void SetActiveWordBrush(DependencyObject element, Brush value) => element.SetValue(ActiveWordBrushProperty, value);

    private static void Changed(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not TextBlock text) return;
        text.Inlines.Clear();
        if (GetFrame(text) is not KaraokeFrame frame)
        {
            text.Text = "";
            return;
        }
        if (frame.Line.Words.Count == 0)
        {
            text.Text = frame.Line.Text;
            return;
        }

        string lyrics = frame.Line.Text;
        int end = 0;
        var pendingBrush = GetPendingBrush(text);
        var activeWordBrush = GetActiveWordBrush(text);
        foreach (var word in frame.Line.Words)
        {
            if (word.Index > end) text.Inlines.Add(new Run { Text = lyrics[end..word.Index] });
            var run = new Run { Text = lyrics.Substring(word.Index, word.Length) };
            switch (word.StateAt(frame.Position))
            {
                case LrcWordState.Upcoming:
                    run.FontWeight = FontWeights.Normal;
                    if (pendingBrush is not null) run.Foreground = pendingBrush;
                    break;
                case LrcWordState.Current:
                    run.FontWeight = FontWeights.ExtraBold;
                    if (activeWordBrush is not null) run.Foreground = activeWordBrush;
                    break;
                default:
                    run.FontWeight = FontWeights.Bold;
                    break;
            }
            text.Inlines.Add(run);
            end = word.Index + word.Length;
        }
        if (end < lyrics.Length) text.Inlines.Add(new Run { Text = lyrics[end..] });
    }
}
