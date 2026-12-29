using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.System;

namespace Aurelia.App;

internal sealed record TrayPopoverQueueEntry(int Offset, string Title, string Subtitle, string Duration);

internal sealed record TrayPopoverState(
    string Title,
    string Artist,
    string Lyric,
    ImageSource? Cover,
    bool IsPlaying,
    bool CanPlay,
    bool CanPrev,
    bool CanNext,
    double PositionSeconds,
    double DurationSeconds,
    string ElapsedText,
    string DurationText,
    bool IsFavorite,
    bool CanFavorite,
    string DacLabel,
    Brush DacDotBrush,
    bool IsHiRes,
    bool IsCdLossless,
    bool IsExclusive,
    double? SharedVolumePercent,
    IReadOnlyList<TrayPopoverQueueEntry> Upcoming);

public sealed partial class TrayPopoverWindow : Window
{
    private const int LogicalWidth = 356;
    private const int LogicalBaseHeight = 222;
    private const int LogicalQueueRowHeight = 40;
    private const int LogicalQueueHeaderHeight = 36;

    private bool _updating;
    private bool _queueExpanded;
    private bool _isOpen;
    private bool _allowClose;
    private int _upcomingCount;
    private long _lastHiddenTicks;

    public event Action? PlayPauseRequested;
    public event Action? PreviousRequested;
    public event Action? NextRequested;
    public event Action? HeartRequested;
    public event Action? DacToggleRequested;
    public event Action? RestoreMainRequested;
    public event Action? ExitAppRequested;
    public event Action<double>? SeekRequested;
    public event Action<double>? VolumeRequested;
    public event Action<int>? JumpQueueRequested;

    public bool IsPopoverOpen => _isOpen;
    public long LastHiddenTicks => _lastHiddenTicks;

    public TrayPopoverWindow()
    {
        InitializeComponent();
        ConfigureBackdrop();
        ConfigurePresenter();
        RootBorder.RequestedTheme = ElementTheme.Dark;
        RootBorder.PreviewKeyDown += OnRootPreviewKeyDown;
        Activated += OnWindowActivated;
        AppWindow.Closing += OnWindowClosing;
    }

    private void ConfigureBackdrop()
    {
        if (DesktopAcrylicController.IsSupported())
        {
            SystemBackdrop = new DesktopAcrylicBackdrop();
        }
        else if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop();
        }
    }

    private void ConfigurePresenter()
    {
        AppWindow.IsShownInSwitchers = false;
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }
    }

    private void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_allowClose)
        {
            args.Cancel = true;
            HidePopover();
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated && _isOpen)
        {
            HidePopover();
        }
    }

    private void OnRootPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape)
        {
            args.Handled = true;
            HidePopover();
        }
    }

    public void ShowNearTray()
    {
        _isOpen = true;
        PositionBottomRight();
        AppWindow.Show();
        Activate();
        // Re-apply after show once XamlRoot DPI scale is guaranteed accurate.
        DispatcherQueue.TryEnqueue(PositionBottomRight);
    }

    public void HidePopover()
    {
        if (_isOpen)
        {
            _lastHiddenTicks = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        _isOpen = false;
        AppWindow.Hide();
    }

    public void ForceClose()
    {
        _allowClose = true;
        _isOpen = false;
        Close();
    }

    private void PositionBottomRight()
    {
        double scale = RootBorder.XamlRoot?.RasterizationScale ?? 1.0;
        int extraLogicalHeight = _queueExpanded
            ? LogicalQueueHeaderHeight + Math.Max(1, _upcomingCount) * LogicalQueueRowHeight
            : 0;
        int widthPx = (int)Math.Ceiling(LogicalWidth * scale);
        int heightPx = (int)Math.Ceiling((LogicalBaseHeight + extraLogicalHeight) * scale);
        int marginX = (int)Math.Ceiling(14 * scale);
        int marginY = (int)Math.Ceiling(10 * scale);

        var workArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        int x = workArea.X + workArea.Width - widthPx - marginX;
        int y = workArea.Y + workArea.Height - heightPx - marginY;
        AppWindow.MoveAndResize(new RectInt32(x, y, widthPx, heightPx));
    }

    internal void UpdateState(TrayPopoverState state)
    {
        _updating = true;
        try
        {
            TitleText.Text = state.Title;
            ArtistText.Text = state.Artist;
            ArtistText.Visibility = string.IsNullOrWhiteSpace(state.Artist) ? Visibility.Collapsed : Visibility.Visible;
            LyricText.Text = state.Lyric;
            LyricText.Visibility = string.IsNullOrWhiteSpace(state.Lyric) ? Visibility.Collapsed : Visibility.Visible;
            if (!ReferenceEquals(CoverImage.Source, state.Cover))
            {
                CoverImage.Source = state.Cover;
            }

            DacLabel.Text = state.DacLabel;
            DacDot.Fill = state.DacDotBrush;
            HiResTag.Visibility = state.IsHiRes ? Visibility.Visible : Visibility.Collapsed;
            CdTag.Visibility = !state.IsHiRes && state.IsCdLossless ? Visibility.Visible : Visibility.Collapsed;

            PlayPauseButton.IsEnabled = state.CanPlay;
            PlayPauseIcon.Symbol = state.IsPlaying ? Symbol.Pause : Symbol.Play;
            PrevButton.IsEnabled = state.CanPrev;
            NextButton.IsEnabled = state.CanNext;

            SeekSlider.IsEnabled = state.CanPlay && state.DurationSeconds > 0;
            SeekSlider.Maximum = Math.Max(1, state.DurationSeconds);
            SeekSlider.Value = Math.Clamp(state.PositionSeconds, 0, SeekSlider.Maximum);
            ElapsedText.Text = state.ElapsedText;
            DurationText.Text = state.DurationText;

            HeartButton.IsEnabled = state.CanFavorite;
            HeartButton.IsChecked = state.IsFavorite;
            HeartIcon.Glyph = state.IsFavorite ? "\uEB52" : "\uEB51";
            HeartIcon.Foreground = GetThemeBrush(state.IsFavorite ? "AureliaHeartBrush" : "AureliaMutedBrush");

            VolumeDacBadge.Visibility = state.IsExclusive ? Visibility.Visible : Visibility.Collapsed;
            VolumeSlider.Visibility = state.IsExclusive ? Visibility.Collapsed : Visibility.Visible;
            VolumeSlider.IsEnabled = !state.IsExclusive && state.SharedVolumePercent.HasValue;
            if (state.SharedVolumePercent is { } vol)
            {
                VolumeSlider.Value = vol;
            }

            RebuildQueue(state.Upcoming);
        }
        finally
        {
            _updating = false;
        }
    }

    private void RebuildQueue(IReadOnlyList<TrayPopoverQueueEntry> upcoming)
    {
        int nextCount = Math.Min(3, upcoming.Count);
        bool countChanged = nextCount != _upcomingCount;
        _upcomingCount = nextCount;

        QueueListPanel.Children.Clear();
        QueueEmptyText.Visibility = nextCount == 0 ? Visibility.Visible : Visibility.Collapsed;

        for (int i = 0; i < nextCount; i++)
        {
            var entry = upcoming[i];
            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel { Spacing = 1 };
            stack.Children.Add(new TextBlock
            {
                Text = entry.Title,
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(new TextBlock
            {
                Text = entry.Subtitle,
                FontSize = 11,
                Foreground = GetThemeBrush("AureliaMutedBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            rowGrid.Children.Add(stack);

            if (!string.IsNullOrWhiteSpace(entry.Duration))
            {
                var dur = new TextBlock
                {
                    Text = entry.Duration,
                    FontSize = 11,
                    FontFamily = new FontFamily("Consolas"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = GetThemeBrush("AureliaMutedBrush")
                };
                Grid.SetColumn(dur, 1);
                rowGrid.Children.Add(dur);
            }

            int offset = entry.Offset;
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(7, 4, 7, 4),
                CornerRadius = new CornerRadius(7),
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Content = rowGrid
            };
            btn.Click += (_, _) => JumpQueueRequested?.Invoke(offset);
            QueueListPanel.Children.Add(btn);
        }

        if (_queueExpanded && _isOpen && countChanged)
        {
            PositionBottomRight();
        }
    }

    private static Brush GetThemeBrush(string key)
    {
        if (Application.Current.Resources.ThemeDictionaries.TryGetValue("Dark", out object? dictObj) &&
            dictObj is ResourceDictionary dict && dict.TryGetValue(key, out object? value) && value is Brush themed)
        {
            return themed;
        }
        return (Brush)Application.Current.Resources[key];
    }

    private void QueueToggleClicked(object sender, RoutedEventArgs args)
    {
        _queueExpanded = !_queueExpanded;
        QueueDrawer.Visibility = _queueExpanded ? Visibility.Visible : Visibility.Collapsed;
        QueueToggleButton.Background = _queueExpanded ? GetThemeBrush("AureliaNavActiveBrush") : null;
        if (_isOpen) PositionBottomRight();
    }

    private void DacChipClicked(object sender, RoutedEventArgs args) => DacToggleRequested?.Invoke();
    private void RestoreAppClicked(object sender, RoutedEventArgs args) => RestoreMainRequested?.Invoke();
    private void ExitAppClicked(object sender, RoutedEventArgs args) => ExitAppRequested?.Invoke();
    private void HeartClicked(object sender, RoutedEventArgs args) => HeartRequested?.Invoke();
    private void PrevClicked(object sender, RoutedEventArgs args) => PreviousRequested?.Invoke();
    private void PlayPauseClicked(object sender, RoutedEventArgs args) => PlayPauseRequested?.Invoke();
    private void NextClicked(object sender, RoutedEventArgs args) => NextRequested?.Invoke();

    private void SeekSliderValueChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (_updating) return;
        SeekRequested?.Invoke(args.NewValue);
    }

    private void VolumeSliderValueChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (_updating) return;
        VolumeRequested?.Invoke(args.NewValue);
    }
}
