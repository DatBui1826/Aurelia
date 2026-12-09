using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Media;
using Windows.Storage.Streams;
using WinRT;
using WinRT.Interop;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private SystemMediaTransportControls? _smtc;
    private string? _smtcLastTitle;
    private string? _smtcLastArtist;
    private MediaPlaybackStatus _smtcLastStatus = MediaPlaybackStatus.Closed;

    [ComImport]
    [Guid("ddb0472d-c911-4a1f-86d9-dc3d71a95f5a")]
    [InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    private interface ISystemMediaTransportControlsInterop
    {
        IntPtr GetForWindow([In] IntPtr appWindow, [In] ref Guid riid);
    }

    private void InitializeSmtc()
    {
        try
        {
            IntPtr hwnd = WindowNative.GetWindowHandle(this);
            if (hwnd == IntPtr.Zero) return;
            var factory = ActivationFactory.Get("Windows.Media.SystemMediaTransportControls");
            var interop = factory.AsInterface<ISystemMediaTransportControlsInterop>();
            Guid smtcIid = typeof(SystemMediaTransportControls).GUID;
            IntPtr smtcPtr = interop.GetForWindow(hwnd, ref smtcIid);
            if (smtcPtr == IntPtr.Zero) return;

            _smtc = MarshalInterface<SystemMediaTransportControls>.FromAbi(smtcPtr);
            Marshal.Release(smtcPtr);

            _smtc.IsEnabled = true;
            _smtc.IsPlayEnabled = true;
            _smtc.IsPauseEnabled = true;
            _smtc.IsStopEnabled = true;
            _smtc.PlaybackStatus = MediaPlaybackStatus.Stopped;
            _smtc.ButtonPressed += OnSmtcButtonPressed;
        }
        catch (Exception error)
        {
            Debug.WriteLine($"SMTC init skipped: {error.Message}");
        }
    }

    private void DisposeSmtc()
    {
        if (_smtc is null) return;
        try
        {
            _smtc.ButtonPressed -= OnSmtcButtonPressed;
            _smtc.IsEnabled = false;
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
        }
        _smtc = null;
    }

    private void OnSmtcButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_closing || _busy) return;
            switch (args.Button)
            {
                case SystemMediaTransportControlsButton.Play:
                    if (PlayButton.IsEnabled && PlaybackIcon.Symbol == Microsoft.UI.Xaml.Controls.Symbol.Play)
                        PlayClicked(PlayButton, new Microsoft.UI.Xaml.RoutedEventArgs());
                    break;
                case SystemMediaTransportControlsButton.Pause:
                case SystemMediaTransportControlsButton.Stop:
                    if (PlayButton.IsEnabled && PlaybackIcon.Symbol == Microsoft.UI.Xaml.Controls.Symbol.Pause)
                        PlayClicked(PlayButton, new Microsoft.UI.Xaml.RoutedEventArgs());
                    break;
                case SystemMediaTransportControlsButton.Next:
                    if (PlayerNext.IsEnabled) NextTrackClicked(PlayerNext, new Microsoft.UI.Xaml.RoutedEventArgs());
                    break;
                case SystemMediaTransportControlsButton.Previous:
                    if (PlayerPrevious.IsEnabled) PreviousTrackClicked(PlayerPrevious, new Microsoft.UI.Xaml.RoutedEventArgs());
                    break;
            }
        });
    }

    private void UpdateSmtcState(bool isPlaying, bool hasTrack)
    {
        if (_smtc is null) return;
        try
        {
            var status = !hasTrack ? MediaPlaybackStatus.Stopped : isPlaying ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
            if (_smtcLastStatus != status)
            {
                _smtcLastStatus = status;
                _smtc.PlaybackStatus = status;
            }
            _smtc.IsPlayEnabled = hasTrack;
            _smtc.IsPauseEnabled = hasTrack;
            _smtc.IsNextEnabled = hasTrack && HasTrackInDirection(previous: false);
            _smtc.IsPreviousEnabled = hasTrack && HasTrackInDirection(previous: true);
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
        }
    }

    private async Task UpdateSmtcMetadataAsync(string title, string? artist, string? album, byte[]? coverBytes)
    {
        if (_smtc is null) return;
        try
        {
            string cleanArtist = artist ?? "";
            if (_smtcLastTitle == title && _smtcLastArtist == cleanArtist && coverBytes is null) return;
            _smtcLastTitle = title;
            _smtcLastArtist = cleanArtist;

            var updater = _smtc.DisplayUpdater;
            updater.Type = MediaPlaybackType.Music;
            updater.MusicProperties.Title = title;
            updater.MusicProperties.Artist = cleanArtist;
            updater.MusicProperties.AlbumTitle = album ?? "";

            if (coverBytes is { Length: > 0 })
            {
                var stream = new InMemoryRandomAccessStream();
                using (var writer = new DataWriter(stream))
                {
                    writer.WriteBytes(coverBytes);
                    await writer.StoreAsync();
                    writer.DetachStream();
                }
                stream.Seek(0);
                updater.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
            }
            else
            {
                updater.Thumbnail = null;
            }
            updater.Update();
        }
        catch (Exception error)
        {
            Debug.WriteLine(error);
        }
    }
}
