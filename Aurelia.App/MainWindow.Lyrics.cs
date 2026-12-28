using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private const int OffsetStep = 100;
    private const int MaxOffset = 60_000;
    private readonly LyricsStore _lyricsStore = new(Path.Combine(DataDirectory, "library.db"));
    private LyricsTrack? _openedLyricsTrack;
    private LyricsTrack? _visibleLyricsTrack;
    private LrcLyrics? _lyrics;
    private bool _lyricsLoading;
    private bool _lyricsEditing;
    private CancellationTokenSource? _lyricsLookupCancellation;
    private int _lyricsOffset;
    private int _activeLyricsLine = -1;
    private LyricsDisplayLine[] _lyricsRows = [];
    private bool _lyricsRenderSubscribed;
    private TimeSpan _lyricsClockAnchor;
    private long _lyricsClockTicks;
    private bool _lyricsClockPlaying;

    private sealed class LyricsDisplayLine(LrcLine line, LrcLine karaokeLine) : INotifyPropertyChanged
    {
        private TimeSpan _wordPosition = TimeSpan.MinValue;
        public event PropertyChangedEventHandler? PropertyChanged;
        public LrcLine Line { get; } = line;
        public string Text => Line.Text;
        public KaraokeFrame Frame => new(karaokeLine, _wordPosition);
        public Visibility Current { get; private set; } = Visibility.Collapsed;
        public Visibility Other => Current == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        public double InactiveOpacity { get; private set; } = 0.44;

        public void SetCurrent(bool current)
        {
            Current = current ? Visibility.Visible : Visibility.Collapsed;
            PropertyChanged?.Invoke(this, new(nameof(Current)));
            PropertyChanged?.Invoke(this, new(nameof(Other)));
        }

        public void SetDistance(int distance)
        {
            double next = distance <= 1 ? 0.48 : distance == 2 ? 0.28 : 0.17;
            if (Math.Abs(InactiveOpacity - next) > 0.005)
            {
                InactiveOpacity = next;
                PropertyChanged?.Invoke(this, new(nameof(InactiveOpacity)));
            }
        }

        public void SetWordPosition(TimeSpan position, bool force = false)
        {
            if (force || Math.Abs((position - _wordPosition).TotalMilliseconds) >= 12)
            {
                _wordPosition = position;
                PropertyChanged?.Invoke(this, new(nameof(Frame)));
            }
        }
    }

    private static LrcLine BuildKaraokeLine(LrcLine line, TimeSpan? nextTime)
    {
        if (line.Words.Count > 0 || string.IsNullOrWhiteSpace(line.Text))
        {
            return line;
        }

        string text = line.Text;
        var spans = new List<(int Index, int Length)>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            int start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
            if (i > start) spans.Add((start, i - start));
        }
        if (spans.Count == 0) return line;

        double rawSeconds = nextTime is { } next && next > line.Time
            ? (next - line.Time).TotalSeconds
            : Math.Clamp(spans.Count * 0.42, 1.5, 5.5);
        double durationSeconds = Math.Clamp(rawSeconds * 0.92, 0.9, 7.0);
        int totalChars = spans.Sum(s => Math.Max(1, s.Length));
        var words = new LrcWord[spans.Count];
        double cursor = 0;
        for (int w = 0; w < spans.Count; w++)
        {
            double slice = durationSeconds * Math.Max(1, spans[w].Length) / totalChars;
            TimeSpan start = line.Time + TimeSpan.FromSeconds(cursor);
            TimeSpan end = line.Time + TimeSpan.FromSeconds(cursor + slice);
            words[w] = new LrcWord(spans[w].Index, spans[w].Length, start, end);
            cursor += slice;
        }
        return line with { Words = words };
    }

    private sealed record LyricsTrack(string Key, string AudioPath, string Name, string? Sidecar,
        string? DriveRevision = null, LyricsPrefetch? Prefetch = null, bool Offline = false)
    {
        public static LyricsTrack ForLocalFile(string path) => new("local:" + path.ToUpperInvariant(),
            path, Path.GetFileName(path), Path.ChangeExtension(path, ".lrc"));

        public static LyricsTrack ForDriveFile(string key, string path, string name, string revision,
            LyricsPrefetch? prefetch, bool offline) => new(key, path, name, null, revision, prefetch, offline);

        public static string DriveKey(string accountId, string fileId) =>
            "drive:" + JsonSerializer.Serialize(new[] { accountId, fileId });

        public string Revision()
        {
            if (DriveRevision is not null)
            {
                return DriveRevision;
            }

            var file = new FileInfo(AudioPath);
            return FormattableString.Invariant($"{file.LastWriteTimeUtc.Ticks}:{file.Length}");
        }
    }

    private void RefreshLyricsTrack(LyricsTrack? track)
    {
        if (ReferenceEquals(track, _visibleLyricsTrack))
        {
            return;
        }

        _lyricsLookupCancellation?.Cancel();
        _visibleLyricsTrack?.Prefetch?.Dispose();
        _visibleLyricsTrack = track;
        _lyricsLoading = track is not null;
        LyricsEmpty.Visibility = track is null ? Visibility.Visible : Visibility.Collapsed;
        UpdateNowLyricsOptions();
        SetLyrics(null, 0, track is null ? "" : "Đang tìm lời bài hát…");
        if (track is not null && _player.Track is { } playingTrack)
        {
            var cancellation = new CancellationTokenSource();
            _lyricsLookupCancellation = cancellation;
            _ = LoadLyricsAsync(track, playingTrack.Duration, cancellation);
        }
    }

    private async Task LoadLyricsAsync(LyricsTrack track, TimeSpan duration, CancellationTokenSource cancellation, bool retryOnline = false)
    {
        CancellationToken token = cancellation.Token;
        try
        {
            var (lyrics, offset, metadata, revision, cached) = await Task.Run(() =>
            {
                var saved = _lyricsStore.Read(track.Key);
                string? text = saved.Text;
                if (text is null && track.Sidecar is { } sidecar && File.Exists(sidecar))
                {
                    text = ReadLrcFile(sidecar);
                }

                if (text is not null)
                {
                    return (ParseLrc(text), saved.Offset, default(LyricsFileMetadata), (string?)null, (OnlineLyrics?)null);
                }

                var metadata = LyricsFileMetadata.Read(track.AudioPath, track.Name);
                if (metadata.Embedded?.Timed is not null)
                {
                    return ((LrcLyrics?)null, saved.Offset, metadata, (string?)null, (OnlineLyrics?)null);
                }

                string revision = track.Revision();
                return ((LrcLyrics?)null, saved.Offset, metadata, revision, retryOnline ? null : _lyricsStore.ReadOnline(track.Key, revision));
            }, token);
            token.ThrowIfCancellationRequested();
            if (!IsCurrentLyricsTrack(track))
            {
                return;
            }

            _lyricsLoading = false;
            if (lyrics is not null)
            {
                SetLyrics(lyrics, offset, "Lời đồng bộ · File .lrc");
                return;
            }

            if (metadata.Embedded?.Timed is { } embeddedTimed)
            {
                SetLyrics(embeddedTimed, offset, "Lời đồng bộ · Nhúng trong FLAC");
                return;
            }

            string? fallbackPlain = metadata.Embedded?.Plain;
            if (cached is not null && (LrclibClient.HasTimedWords(cached.Synced) || fallbackPlain is null))
            {
                SetOnlineLyrics(cached, offset);
                return;
            }

            if (track.Offline)
            {
                if (fallbackPlain is not null)
                {
                    SetLyrics(null, offset, "Lời thường · Nhúng trong FLAC", fallbackPlain);
                }
                else
                {
                    SetLyrics(null, offset, "Chưa có lời lưu trên máy. Bạn có thể chọn một file .lrc.");
                }
                return;
            }

            if (fallbackPlain is not null)
            {
                SetLyrics(null, offset, "Đang tìm lời đồng bộ từ LRCLIB…", fallbackPlain);
            }
            else
            {
                SetLyrics(null, offset, "Đang tìm lời từ LRCLIB…");
            }
            OnlineLyrics? online = await FindOnlineLyricsAsync(track, metadata.Query, duration, token, retryOnline);
            token.ThrowIfCancellationRequested();
            if (!IsCurrentLyricsTrack(track))
            {
                return;
            }

            if (online is null || (!LrclibClient.HasTimedWords(online.Synced) && fallbackPlain is not null))
            {
                if (fallbackPlain is not null)
                {
                    SetLyrics(null, offset, "Lời thường · Nhúng trong FLAC", fallbackPlain);
                }
                else
                {
                    ShowLyricsStatus("Chưa tìm thấy lời khớp. Bạn có thể tìm thủ công trên LRCLIB hoặc chọn file .lrc.");
                }
                return;
            }

            var stored = await Task.Run(() =>
            {
                if (_lyricsStore.SaveOnline(track.Key, revision!, online))
                {
                    return (Manual: (LrcLyrics?)null, Offset: 0);
                }

                var manual = _lyricsStore.Read(track.Key);
                return (Manual: manual.Text is null ? null : ParseLrc(manual.Text), manual.Offset);
            }, token);
            if (IsCurrentLyricsTrack(track) && !token.IsCancellationRequested)
            {
                if (stored.Manual is { } manual)
                {
                    SetLyrics(manual, stored.Offset, "Lời đồng bộ · File .lrc");
                }
                else
                {
                    SetOnlineLyrics(online, _lyricsOffset);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (IsCurrentLyricsTrack(track) && !token.IsCancellationRequested)
            {
                ShowLyricsStatus(exception is HttpRequestException or OperationCanceledException or JsonException
                    ? "Chưa kết nối được với LRCLIB. Bạn vẫn có thể chọn file .lrc hoặc thử mở lại bài."
                    : LyricsError(exception));
            }
        }
        finally
        {
            track.Prefetch?.Dispose();
            if (ReferenceEquals(_lyricsLookupCancellation, cancellation))
            {
                _lyricsLookupCancellation = null;
            }

            cancellation.Dispose();
            if (IsCurrentLyricsTrack(track))
            {
                _lyricsLoading = false;
                UpdateLyricsControls();
            }
        }
    }

    private async void ChooseLyricsClicked(object sender, RoutedEventArgs args)
    {
        if (_visibleLyricsTrack is not { } track || !CanEditLyrics)
        {
            return;
        }

        _lyricsEditing = true;
        UpdateLyricsControls();
        try
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".lrc");
            var file = await picker.PickSingleFileAsync();
            if (file is null || !IsCurrentLyricsTrack(track))
            {
                return;
            }

            string path = file.Path;
            var (lyrics, text) = await Task.Run(() =>
            {
                string source = ReadLrcFile(path);
                return (ParseLrc(source), source);
            });
            if (!IsCurrentLyricsTrack(track))
            {
                return;
            }

            await Task.Run(() => _lyricsStore.SaveText(track.Key, text));
            if (IsCurrentLyricsTrack(track))
            {
                _lyricsLookupCancellation?.Cancel();
                track.Prefetch?.Dispose();
                SetLyrics(lyrics, _lyricsOffset, "Lời đồng bộ · File .lrc");
            }
        }
        catch (Exception exception)
        {
            if (IsCurrentLyricsTrack(track))
            {
                ShowLyricsStatus(LyricsError(exception));
            }
        }
        finally
        {
            _lyricsEditing = false;
            if (!_closing)
            {
                UpdateLyricsControls();
            }
        }
    }

    private async void FindLyricsClicked(object sender, RoutedEventArgs args)
    {
        if (!CanEditLyrics || _visibleLyricsTrack is not { } track || _player.Track is not { } playing) return;
        _lyricsLookupCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _lyricsLookupCancellation = cancellation;
        _lyricsLoading = true;
        ShowLyricsStatus("Đang tìm lời từ LRCLIB…");
        UpdateLyricsControls();
        await LoadLyricsAsync(track, playing.Duration, cancellation, retryOnline: true);
    }

    private async void LyricsLineClicked(object sender, ItemClickEventArgs args)
    {
        if (!CanEditLyrics || _lyrics is not { } lyrics || args.ClickedItem is not LyricsDisplayLine row)
        {
            return;
        }

        TimeSpan position = lyrics.GetSeekPosition(row.Line, _lyricsOffset);
        await RunCommandAsync(() => Task.Run(() => _player.Seek(position)));
    }

    private async void AdvanceLyricsClicked(object sender, RoutedEventArgs args) => await SaveLyricsOffsetAsync(_lyricsOffset + OffsetStep);
    private async void DelayLyricsClicked(object sender, RoutedEventArgs args) => await SaveLyricsOffsetAsync(_lyricsOffset - OffsetStep);
    private async void ResetLyricsClicked(object sender, RoutedEventArgs args) => await SaveLyricsOffsetAsync(0);

    private async Task SaveLyricsOffsetAsync(int offset)
    {
        if (_visibleLyricsTrack is not { } track || !CanEditLyrics || _lyrics is null)
        {
            return;
        }

        offset = Math.Clamp(offset, -MaxOffset, MaxOffset);
        _lyricsEditing = true;
        UpdateLyricsControls();
        try
        {
            await Task.Run(() => _lyricsStore.SaveOffset(track.Key, offset));
            if (IsCurrentLyricsTrack(track))
            {
                _lyricsOffset = offset;
                UpdateLyricsOffsetLabel();
                UpdatePosition();
            }
        }
        catch (Exception exception)
        {
            if (IsCurrentLyricsTrack(track))
            {
                ShowLyricsStatus(LyricsError(exception));
            }
        }
        finally
        {
            _lyricsEditing = false;
            if (!_closing)
            {
                UpdateLyricsControls();
            }
        }
    }

    private void SetLyrics(LrcLyrics? lyrics, int offset, string status, string? plain = null)
    {
        _lyrics = lyrics;
        NowWordSync.Visibility = lyrics?.HasWordTiming == true ? Visibility.Visible : Visibility.Collapsed;
        _lyricsOffset = offset;
        _activeLyricsLine = -1;
        _lyricsRows = lyrics is null ? [] : lyrics.Lines.Select((line, index) =>
        {
            TimeSpan? nextTime = index + 1 < lyrics.Lines.Count ? lyrics.Lines[index + 1].Time : null;
            return new LyricsDisplayLine(line, BuildKaraokeLine(line, nextTime));
        }).ToArray();
        LyricsLines.ItemsSource = _lyricsRows;
        LyricsLines.SelectedIndex = -1;
        LyricsLines.Visibility = lyrics is null ? Visibility.Collapsed : Visibility.Visible;
        LyricsTiming.Visibility = LyricsLines.Visibility;
        UpdateNowLyricsOptions();
        PlainLyrics.Text = plain ?? "";
        PlainLyricsPanel.Visibility = string.IsNullOrWhiteSpace(plain) ? Visibility.Collapsed : Visibility.Visible;
        LyricsAutoScroll.IsEnabled = lyrics is not null;
        ShowLyricsStatus(lyrics?.HasWordTiming == true ? status.Replace("Lời đồng bộ", "Đồng bộ từng từ", StringComparison.Ordinal) : status);
        UpdateLyricsOffsetLabel();
        UpdateLyricsControls();
        UpdatePosition();
        UpdateLyricsRenderSubscription();
        QueueLyricsFollow();
    }

    private void SetOnlineLyrics(OnlineLyrics online, int offset)
    {
        if (online.Instrumental)
        {
            SetLyrics(null, offset, "Bản nhạc không lời · LRCLIB");
        }
        else if (online.Synced is not null && LrclibClient.HasTimedWords(online.Synced))
        {
            SetLyrics(LrcLyrics.Parse(online.Synced), offset, "Lời đồng bộ · LRCLIB");
        }
        else
        {
            SetLyrics(null, offset, "Lời thường (không có mốc thời gian đồng bộ) · LRCLIB", online.Plain);
        }
    }

    private void UpdateLyricsPosition(TimeSpan position, bool isPlaying = false)
    {
        _lyricsClockAnchor = position;
        _lyricsClockTicks = Stopwatch.GetTimestamp();
        _lyricsClockPlaying = isPlaying;
        UpdateLyricsRenderSubscription();

        if (_lyrics is not { } lyrics)
        {
            return;
        }

        int active = lyrics.FindActiveLine(position, _lyricsOffset);
        TimeSpan wordPos = lyrics.GetTimingPosition(position, _lyricsOffset);
        if (active != _activeLyricsLine || LyricsLines.SelectedIndex != active)
        {
            bool changed = active != _activeLyricsLine;
            int previousActive = _activeLyricsLine;
            if (changed && previousActive >= 0 && previousActive < _lyricsRows.Length)
            {
                _lyricsRows[previousActive].SetCurrent(false);
            }
            _activeLyricsLine = active;
            LyricsLines.SelectedIndex = active;
            if (changed)
            {
                if (active >= 0)
                {
                    _lyricsRows[active].SetCurrent(true);
                    _lyricsRows[active].SetWordPosition(wordPos, force: true);
                }
                UpdateLyricsDepthOpacity(active, previousActive);
                ScrollToActiveLyricsLine();
            }
            else if (active >= 0)
            {
                _lyricsRows[active].SetWordPosition(wordPos);
            }
        }
        else if (active >= 0)
        {
            _lyricsRows[active].SetWordPosition(wordPos);
        }
    }

    private void UpdateLyricsDepthOpacity(int active, int previousActive)
    {
        if (_lyricsRows.Length == 0) return;
        bool fullPass = active < 0 || previousActive < 0;
        int min = fullPass ? 0 : Math.Max(0, Math.Min(active, previousActive) - 4);
        int max = fullPass ? _lyricsRows.Length - 1 : Math.Min(_lyricsRows.Length - 1, Math.Max(active, previousActive) + 4);
        for (int i = min; i <= max; i++)
        {
            _lyricsRows[i].SetDistance(active < 0 ? 1 : Math.Abs(i - active));
        }
    }

    private void UpdateLyricsRenderSubscription()
    {
        bool shouldRun = !_closing && _lyrics is not null && _lyricsClockPlaying && LyricsPaneVisible;
        if (shouldRun && !_lyricsRenderSubscribed)
        {
            CompositionTarget.Rendering += OnLyricsRendering;
            _lyricsRenderSubscribed = true;
        }
        else if (!shouldRun && _lyricsRenderSubscribed)
        {
            CompositionTarget.Rendering -= OnLyricsRendering;
            _lyricsRenderSubscribed = false;
        }
    }

    private void OnLyricsRendering(object? sender, object args)
    {
        if (_closing || _lyrics is not { } lyrics || !_lyricsClockPlaying || !LyricsPaneVisible)
        {
            UpdateLyricsRenderSubscription();
            return;
        }

        if (_activeLyricsLine < 0 || _activeLyricsLine >= _lyricsRows.Length) return;
        double elapsedSec = Math.Clamp(Stopwatch.GetElapsedTime(_lyricsClockTicks).TotalSeconds, 0.0, 0.18);
        TimeSpan smoothPos = _lyricsClockAnchor + TimeSpan.FromSeconds(elapsedSec);
        TimeSpan wordPos = lyrics.GetTimingPosition(smoothPos, _lyricsOffset);
        _lyricsRows[_activeLyricsLine].SetWordPosition(wordPos);
    }

    private void LyricsAutoScrollClicked(object sender, RoutedEventArgs args) => ScrollToActiveLyricsLine();

    private void ScrollToActiveLyricsLine(bool animate = true)
    {
        int targetIndex = _activeLyricsLine;
        if (targetIndex < 0 || targetIndex >= _lyricsRows.Length || !LyricsAutoScroll.IsChecked || !LyricsPaneVisible)
        {
            return;
        }
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closing || targetIndex != _activeLyricsLine || targetIndex >= _lyricsRows.Length || !LyricsAutoScroll.IsChecked || !LyricsPaneVisible)
            {
                return;
            }
            LyricsLines.UpdateLayout();
            if (LyricsLines.ContainerFromIndex(targetIndex) is not FrameworkElement)
            {
                LyricsLines.ScrollIntoView(_lyricsRows[targetIndex], ScrollIntoViewAlignment.Leading);
                LyricsLines.UpdateLayout();
            }
            if (LyricsLines.ContainerFromIndex(targetIndex) is FrameworkElement line)
            {
                line.StartBringIntoView(new BringIntoViewOptions
                {
                    VerticalAlignmentRatio = 0.42,
                    AnimationDesired = animate && _nowUiSettings.AnimationsEnabled
                });
            }
        });
    }

    private void UpdateLyricsOffsetLabel() => LyricsTiming.Text =
        $"Độ lệch · {_lyricsOffset:+0;-0;0} ms";

    private void ShowLyricsStatus(string message)
    {
        LyricsStatus.Text = message;
        bool hasLyrics = _lyrics is not null || PlainLyricsPanel.Visibility == Visibility.Visible;
        LyricsStatus.Visibility = !hasLyrics && message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool IsCurrentLyricsTrack(LyricsTrack track) => !_closing && ReferenceEquals(track, _visibleLyricsTrack);

    private bool CanEditLyrics => !_closing && !_busy && _driveCancellation is null && !_lyricsLoading && !_lyricsEditing;

    private void UpdateLyricsControls()
    {
        bool ready = CanEditLyrics;
        ChooseLyricsButton.IsEnabled = ready;
        SearchLyricsOnlineButton.IsEnabled = ready;
        LyricsEmptyActions.Visibility = _visibleLyricsTrack is not null && !_lyricsLoading && _lyrics is null &&
            PlainLyricsPanel.Visibility != Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        AddLyricsInline.IsEnabled = ready;
        FindLyricsInline.IsEnabled = ready;
        LyricsLines.IsItemClickEnabled = ready;
        AdvanceLyricsButton.IsEnabled = ready && _lyricsOffset < MaxOffset;
        DelayLyricsButton.IsEnabled = ready && _lyricsOffset > -MaxOffset;
        ResetLyricsButton.IsEnabled = ready && _lyricsOffset != 0;
    }

    private static LrcLyrics ParseLrc(string text)
    {
        LrcLyrics lyrics = LrcLyrics.Parse(text);
        return lyrics.Lines.Any(line => line.Text.Length > 0) ? lyrics :
            throw new InvalidDataException("File .lrc không có dòng lời kèm mốc thời gian hợp lệ.");
    }

    private static string ReadLrcFile(string path)
    {
        if (!Path.GetExtension(path).Equals(".lrc", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Hãy chọn file có đuôi .lrc.");
        }

        using var stream = File.OpenRead(path);
        if (stream.Length > 1_048_576)
        {
            throw new InvalidDataException("File lời lớn hơn 1 MiB. Hãy thử một file .lrc khác.");
        }

        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return new UTF8Encoding(false, true).GetString(bytes);
    }

    private static string LyricsError(Exception exception) => exception switch
    {
        InvalidDataException => exception.Message,
        DecoderFallbackException => "File lời phải ở định dạng UTF-8.",
        _ => "Không đọc hoặc lưu được lời bài hát. Hãy thử lại."
    };
}
