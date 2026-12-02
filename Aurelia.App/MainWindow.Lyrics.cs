using System.Text;
using System.Text.Json;
using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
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
    private int _lyricsOffset;
    private int _activeLyricsLine = -1;

    private sealed record LyricsTrack(string Key, string? Sidecar)
    {
        public static LyricsTrack ForLocalFile(string path) => new("local:" + path.ToUpperInvariant(),
            Path.ChangeExtension(path, ".lrc"));

        public static LyricsTrack ForDriveFile(string accountId, string fileId) =>
            new("drive:" + JsonSerializer.Serialize(new[] { accountId, fileId }), null);
    }

    private void RefreshLyricsTrack(LyricsTrack? track)
    {
        if (ReferenceEquals(track, _visibleLyricsTrack))
        {
            return;
        }

        _visibleLyricsTrack = track;
        _lyricsLoading = track is not null;
        LyricsPanel.Visibility = track is null ? Visibility.Collapsed : Visibility.Visible;
        SetLyrics(null, 0, track is null ? "" : "Đang tìm lời bài hát…");
        if (track is not null)
        {
            _ = LoadLyricsAsync(track);
        }
    }

    private async Task LoadLyricsAsync(LyricsTrack track)
    {
        try
        {
            var (lyrics, offset) = await Task.Run(() =>
            {
                var saved = _lyricsStore.Read(track.Key);
                string? text = saved.Text;
                if (text is null && track.Sidecar is { } sidecar && File.Exists(sidecar))
                {
                    text = ReadLrcFile(sidecar);
                }

                return (text is null ? null : ParseLrc(text), saved.Offset);
            });
            if (IsCurrentLyricsTrack(track))
            {
                SetLyrics(lyrics, offset, lyrics is null ? "Chưa có lời. Bạn có thể chọn một file .lrc." : "");
            }
        }
        catch (Exception exception)
        {
            if (IsCurrentLyricsTrack(track))
            {
                SetLyrics(null, 0, LyricsError(exception));
            }
        }
        finally
        {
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
                SetLyrics(lyrics, _lyricsOffset, "");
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

    private async void LyricsLineClicked(object sender, ItemClickEventArgs args)
    {
        if (!CanEditLyrics || _lyrics is not { } lyrics || args.ClickedItem is not LrcLine line)
        {
            return;
        }

        TimeSpan position = lyrics.GetSeekPosition(line, _lyricsOffset);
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
                ShowLyricsStatus("");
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

    private void SetLyrics(LrcLyrics? lyrics, int offset, string status)
    {
        _lyrics = lyrics;
        _lyricsOffset = offset;
        _activeLyricsLine = -1;
        LyricsLines.ItemsSource = lyrics?.Lines;
        LyricsLines.SelectedIndex = -1;
        LyricsLines.Visibility = lyrics is null ? Visibility.Collapsed : Visibility.Visible;
        LyricsTiming.Visibility = LyricsLines.Visibility;
        ShowLyricsStatus(status);
        UpdateLyricsOffsetLabel();
        UpdateLyricsControls();
        UpdatePosition();
    }

    private void UpdateLyricsPosition(TimeSpan position)
    {
        if (_lyrics is not { } lyrics)
        {
            return;
        }

        int active = lyrics.FindActiveLine(position, _lyricsOffset);
        if (active != _activeLyricsLine || LyricsLines.SelectedIndex != active)
        {
            bool changed = active != _activeLyricsLine;
            _activeLyricsLine = active;
            LyricsLines.SelectedIndex = active;
            if (changed)
            {
                ScrollToActiveLyricsLine();
            }
        }
    }

    private void LyricsAutoScrollChecked(object sender, RoutedEventArgs args) => ScrollToActiveLyricsLine();

    private void ScrollToActiveLyricsLine()
    {
        if (_lyrics is { } lyrics && _activeLyricsLine >= 0 && LyricsAutoScroll.IsChecked == true)
        {
            LyricsLines.ScrollIntoView(lyrics.Lines[_activeLyricsLine]);
        }
    }

    private void UpdateLyricsOffsetLabel() => LyricsOffsetLabel.Text = _lyricsOffset switch
    {
        > 0 => $"Hiện lời sớm hơn {_lyricsOffset} ms",
        < 0 => $"Hiện lời trễ hơn {-_lyricsOffset} ms",
        _ => "Dùng thời gian trong file lời"
    };

    private void ShowLyricsStatus(string message)
    {
        LyricsStatus.Text = message;
        LyricsStatus.Visibility = message.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool IsCurrentLyricsTrack(LyricsTrack track) => !_closing && ReferenceEquals(track, _visibleLyricsTrack);

    private bool CanEditLyrics => !_closing && !_busy && _driveCancellation is null && !_lyricsLoading && !_lyricsEditing;

    private void UpdateLyricsControls()
    {
        bool ready = CanEditLyrics;
        ChooseLyricsButton.IsEnabled = ready;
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
