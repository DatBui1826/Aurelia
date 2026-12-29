using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.Storage.Pickers;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private async void EditLocalTrackTagsClicked(object sender, RoutedEventArgs args)
    {
        if (_busy || _closing || ExtractLocalTrack((sender as FrameworkElement)?.Tag) is not { } track || Content.XamlRoot is not { } root)
        {
            return;
        }
        if (!File.Exists(track.Path)) return;

        AudioFileTags initialTags;
        byte[]? initialCover;
        try
        {
            (initialTags, initialCover) = await Task.Run(() =>
            {
                using var f = TagLib.File.Create(track.Path, TagLib.ReadStyle.None);
                return (AudioFileTags.FromTag(f.Tag), ReadCoverBytes(f.Tag));
            });
        }
        catch (Exception error)
        {
            ShowDriveStatus(InfoBarSeverity.Error, $"Không đọc được tag của file: {error.Message}");
            return;
        }

        byte[]? newCoverBytes = null;
        string? newCoverMime = null;

        var coverPreview = new Image { Width = 76, Height = 76, Stretch = Stretch.UniformToFill };
        if (initialCover is not null)
        {
            coverPreview.Source = await DecodeCoverAsync(initialCover, 160);
        }
        var coverFrame = new Border
        {
            Width = 76, Height = 76, CornerRadius = new CornerRadius(10),
            Background = GetThemeBrush("AureliaRailBrush"),
            BorderBrush = GetThemeBrush("AureliaBorderBrush"),
            BorderThickness = new Thickness(1),
            Child = coverPreview
        };
        var pickCoverBtn = new Button { Content = "Đổi ảnh bìa…", VerticalAlignment = VerticalAlignment.Center };
        pickCoverBtn.Click += async (_, _) =>
        {
            var picker = new FileOpenPicker(AppWindow.Id);
            picker.FileTypeFilter.Add(".jpg");
            picker.FileTypeFilter.Add(".jpeg");
            picker.FileTypeFilter.Add(".png");
            if (await picker.PickSingleFileAsync() is { } file)
            {
                byte[] bytes = await File.ReadAllBytesAsync(file.Path);
                if (bytes.Length <= 4 * 1024 * 1024)
                {
                    newCoverBytes = bytes;
                    newCoverMime = file.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg";
                    coverPreview.Source = await DecodeCoverAsync(bytes, 160);
                }
            }
        };

        var coverRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        coverRow.Children.Add(coverFrame);
        coverRow.Children.Add(pickCoverBtn);

        var titleBox = new TextBox { Header = "Tên bài hát", Text = initialTags.Title ?? track.DisplayTitle };
        var artistBox = new TextBox { Header = "Nghệ sĩ", Text = initialTags.Artist ?? "" };
        var albumBox = new TextBox { Header = "Album", Text = initialTags.Album ?? "" };
        var albumArtistBox = new TextBox { Header = "Nghệ sĩ Album", Text = initialTags.AlbumArtist ?? "" };
        var genreBox = new TextBox
        {
            Header = "Thể loại (phân tách bằng dấu phẩy)",
            Text = string.Join(", ", initialTags.Genres),
            PlaceholderText = "Ví dụ: Indie, Acoustic, Rap"
        };
        var trackNumBox = new TextBox
        {
            Header = "Số track",
            Text = initialTags.TrackNumber > 0 ? initialTags.TrackNumber.ToString() : "",
            PlaceholderText = "1"
        };

        var body = new StackPanel { Spacing = 8, MinWidth = 380 };
        body.Children.Add(coverRow);
        body.Children.Add(titleBox);
        body.Children.Add(artistBox);
        body.Children.Add(albumBox);
        body.Children.Add(albumArtistBox);
        body.Children.Add(genreBox);
        body.Children.Add(trackNumBox);

        var dialog = new ContentDialog
        {
            Title = "Sửa thông tin & ảnh bìa",
            Content = new ScrollViewer { Content = body, MaxHeight = 460 },
            PrimaryButtonText = "Lưu vào file",
            CloseButtonText = "Hủy",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = root,
            RequestedTheme = Shell.RequestedTheme
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        string newTitle = titleBox.Text.Trim();
        string[] newArtists = artistBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string newAlbum = albumBox.Text.Trim();
        string[] newAlbumArtists = albumArtistBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string[] newGenres = genreBox.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        uint.TryParse(trackNumBox.Text.Trim(), out uint newTrackNum);

        bool wasCurrentFile = _openedLyricsTrack is { } active &&
            string.Equals(active.AudioPath, track.Path, StringComparison.OrdinalIgnoreCase);
        bool wasPlaying = wasCurrentFile && PlaybackIcon.Symbol == Symbol.Pause;
        TimeSpan savedPos = wasCurrentFile ? TimeSpan.FromSeconds(Timeline.Value) : TimeSpan.Zero;

        try
        {
            await RunCommandAsync(() => Task.Run(() =>
            {
                if (wasCurrentFile) _player.Dispose();
                using (var file = TagLib.File.Create(track.Path))
                {
                    file.Tag.Title = newTitle.Length > 0 ? newTitle : null;
                    file.Tag.Performers = newArtists;
                    file.Tag.Album = newAlbum.Length > 0 ? newAlbum : null;
                    file.Tag.AlbumArtists = newAlbumArtists;
                    file.Tag.Genres = newGenres;
                    file.Tag.Track = newTrackNum;
                    if (newCoverBytes is not null && newCoverMime is not null)
                    {
                        var pic = new TagLib.Picture(new TagLib.ByteVector(newCoverBytes))
                        {
                            Type = TagLib.PictureType.FrontCover,
                            MimeType = newCoverMime
                        };
                        file.Tag.Pictures = [pic];
                    }
                    file.Save();
                }

                if (wasCurrentFile)
                {
                    _player.Open(track.Path);
                    if (savedPos > TimeSpan.Zero) _player.Seek(savedPos);
                    if (wasPlaying) _player.SetPlaying(true);
                }
            }));

            if (!_closing)
            {
                InvalidateCoverCache(track.Path);
                try { _localLibraryCache.Invalidate(track.Path); } catch { }
                _nowArtworkRequested = null;
                UpdateNowPlayingTrack(_player.Track);
                await LoadLocalFolderAsync(choose: false);
                ShowDriveStatus(InfoBarSeverity.Success, $"Đã lưu thông tin & ảnh bìa cho \"{newTitle}\".");
            }
        }
        catch (Exception error)
        {
            ShowDriveStatus(InfoBarSeverity.Error, $"Không lưu được tag: {error.Message}");
        }
    }
}
