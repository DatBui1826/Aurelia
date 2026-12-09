using System.ComponentModel;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private static readonly (uint Start, uint Middle, uint End)[] ExplorePalettes =
    [
        (0x142E3E, 0x507E73, 0xF5A66E), (0x331E47, 0x934A65, 0xFFAD7F),
        (0x132E35, 0x3D6F61, 0xBBE5C0), (0x343152, 0xB6714F, 0xFFDE9E),
        (0x281F4D, 0x624F9E, 0xE8A6D9), (0x372941, 0xA65E4E, 0xFFD09E),
    ];
    private readonly ExploreSavedStore _exploreSavedStore = new(Path.Combine(DataDirectory, "library.db"));
    private readonly List<ExploreCard> _savedExploreCards = [];
    private ExploreCard[]? _exploreCards;
    private ExploreCard? _playingExploreSample;
    private Task? _exploreLoadTask;
    private bool _exploreSavedLoaded;
    private bool _exploreSaving;

    private Task EnsureExploreAsync()
    {
        if (_exploreCards is null)
        {
            var covers = ExplorePalettes.Select(CreateExploreCover).ToArray();
            _exploreCards = ExploreCatalog.Tracks.Select(track => new ExploreCard(track, covers[track.Cover])).ToArray();
            RenderExploreGenre();
        }
        if (_exploreSavedLoaded)
        {
            return Task.CompletedTask;
        }
        if (_exploreLoadTask is { IsCompleted: false })
        {
            return _exploreLoadTask;
        }
        return _exploreLoadTask = ReadExploreSavedAsync(_exploreCards);
    }

    private async Task ReadExploreSavedAsync(ExploreCard[] cards)
    {
        try
        {
            var saved = await Task.Run(_exploreSavedStore.ReadAll);
            if (_closing)
            {
                return;
            }
            var byId = cards.ToDictionary(card => card.Track.Id, StringComparer.Ordinal);
            foreach (string id in saved)
            {
                if (byId.TryGetValue(id, out ExploreCard? card))
                {
                    card.SetSaved(true);
                    _savedExploreCards.Add(card);
                }
            }
            _exploreSavedLoaded = true;
            ExploreStatus.IsOpen = false;
            RenderExploreSaved();
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            if (!_closing)
            {
                ReportExploreSaveError("Chưa đọc được danh sách đã lưu. Mở lại Khám phá để thử lại.");
            }
        }
    }

    private void ExploreGenreChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) => RenderExploreGenre();

    private void RenderExploreGenre()
    {
        if (_exploreCards is null)
        {
            return;
        }
        string? genre = ExploreGenres.SelectedItem?.Text;
        var matching = _exploreCards.Where(card => genre is null or "Tất cả" || card.Track.Genre == genre).ToArray();
        ExploreReleases.ItemsSource = matching.Where(card => card.Track.ReleaseOrder > 0)
            .OrderBy(card => card.Track.ReleaseOrder).ToArray();
        ExploreChart.ItemsSource = matching.Where(card => card.Track.ChartRank > 0).OrderBy(card => card.Track.ChartRank)
            .Take(4).Select((card, index) => new ExploreRow(card, index + 1)).ToArray();
        if (ExploreShelf.HorizontalOffset > 0)
        {
            ExploreShelf.ScrollTo(0, 0, new ScrollingScrollOptions(ScrollingAnimationMode.Disabled));
        }
    }

    private void RenderExploreSaved()
    {
        ExploreSavedItems.ItemsSource = _savedExploreCards.Select(card => new ExploreRow(card)).ToArray();
        ExploreSavedEmpty.Visibility = _savedExploreCards.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ExploreShelfClicked(object sender, RoutedEventArgs args)
    {
        double direction = ((Button)sender).Tag?.ToString() == "-1" ? -1 : 1;
        double offset = ExploreShelf.HorizontalOffset + direction * ExploreShelf.ViewportWidth * 0.8;
        ExploreShelf.ScrollTo(Math.Clamp(offset, 0, ExploreShelf.ScrollableWidth), 0);
    }

    private void ExploreShelfChanged(ScrollView sender, object args) => UpdateExploreShelfButtons();
    private void ExploreShelfSizeChanged(object sender, SizeChangedEventArgs args) => UpdateExploreShelfButtons();

    private void UpdateExploreShelfButtons()
    {
        if (ExploreShelf is null || ExploreShelfNext is null)
        {
            return;
        }
        ExploreShelfPrevious.IsEnabled = ExploreShelf.HorizontalOffset > 1;
        ExploreShelfNext.IsEnabled = ExploreShelf.HorizontalOffset + 1 < ExploreShelf.ScrollableWidth;
    }

    private async void ExploreSaveClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: ExploreCard card } button || _exploreSaving || _closing)
        {
            return;
        }

        _exploreSaving = true;
        try
        {
            await EnsureExploreAsync();
            if (!_exploreSavedLoaded || _closing)
            {
                return;
            }

            bool saved = !card.IsSaved;
            bool restoreFocus = !saved && button.FocusState == FocusState.Keyboard && button.DataContext is ExploreRow { Rank: null };
            int previousIndex = _savedExploreCards.IndexOf(card);
            await Task.Run(() => _exploreSavedStore.SetSaved(card.Track.Id, saved));
            if (_closing)
            {
                return;
            }

            card.SetSaved(saved);
            if (saved)
            {
                _savedExploreCards.Add(card);
            }
            else
            {
                _savedExploreCards.Remove(card);
            }
            ExploreStatus.IsOpen = false;
            RenderExploreSaved();
            if (restoreFocus)
            {
                ExploreSavedItems.UpdateLayout();
                int next = Math.Min(previousIndex, _savedExploreCards.Count - 1);
                if (next >= 0 && ExploreSavedItems.ContainerFromIndex(next) is DependencyObject container &&
                    Microsoft.UI.Xaml.Input.FocusManager.FindFirstFocusableElement(container) is UIElement control)
                {
                    control.Focus(FocusState.Keyboard);
                }
                else
                {
                    ExploreGenres.SelectedItem?.Focus(FocusState.Keyboard);
                }
            }
        }
        catch (Exception exception) when (exception is SqliteException or IOException or UnauthorizedAccessException)
        {
            if (!_closing)
            {
                ReportExploreSaveError("Chưa cập nhật được danh sách đã lưu. Thử lại sau.");
            }
        }
        finally
        {
            _exploreSaving = false;
        }
    }

    private void ReportExploreSaveError(string message)
    {
        ExploreStatus.Severity = InfoBarSeverity.Error;
        ExploreStatus.Message = message;
        ExploreStatus.IsOpen = true;
        ExploreStatus.StartBringIntoView();
    }

    private async void ExplorePlayClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { Tag: ExploreCard card } || _busy || _closing || _driveCancellation is not null)
        {
            return;
        }

        _driveNoticeForPlayback = false;
        UpdateNowDriveStatus();
        string path = Path.Combine(AppContext.BaseDirectory, "ExploreSamples", card.Track.Id + ".wav");
        await RunCommandAsync(() => Task.Run(() => OpenLocalPlayback(path, card)));
    }

    private static LinearGradientBrush CreateExploreCover((uint Start, uint Middle, uint End) colors)
    {
        static Color FromRgb(uint hex) => Color.FromArgb(255, (byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);
        return new LinearGradientBrush
        {
            StartPoint = new Point(0.08, 0.93), EndPoint = new Point(0.92, 0.07),
            GradientStops =
            {
                new GradientStop { Color = FromRgb(colors.Start), Offset = 0 },
                new GradientStop { Color = FromRgb(colors.Middle), Offset = 0.61 },
                new GradientStop { Color = FromRgb(colors.End), Offset = 1 },
            },
        };
    }

    private sealed class ExploreCard(ExploreTrack track, Brush cover) : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        public ExploreTrack Track { get; } = track;
        public string Title => Track.Title;
        public string Artist => Track.Artist;
        public Brush Cover { get; } = cover;
        public bool IsSaved { get; private set; }
        public string PlayName => $"Nghe thử 30 giây · {Title} · {Artist}";
        public string SaveLabel => IsSaved ? "Bỏ lưu" : "Lưu";
        public string CardSaveLabel => IsSaved ? "Bỏ lưu" : "Lưu để nghe sau";
        public Visibility SavedBookmark => IsSaved ? Visibility.Visible : Visibility.Collapsed;
        public string SaveName => $"{CardSaveLabel} · {Title} · {Artist}";

        public void SetSaved(bool saved)
        {
            IsSaved = saved;
            PropertyChanged?.Invoke(this, new(nameof(SaveLabel)));
            PropertyChanged?.Invoke(this, new(nameof(CardSaveLabel)));
            PropertyChanged?.Invoke(this, new(nameof(SavedBookmark)));
            PropertyChanged?.Invoke(this, new(nameof(SaveName)));
        }
    }

    private sealed record ExploreRow(ExploreCard Card, int? Rank = null)
    {
        public Visibility RankVisibility => Rank is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
