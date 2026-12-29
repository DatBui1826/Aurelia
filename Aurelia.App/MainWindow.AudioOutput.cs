using System.Diagnostics;
using System.Runtime.InteropServices;
using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using NAudio.CoreAudioApi;

namespace Aurelia.App;

public sealed partial class MainWindow
{
    private MMDeviceEnumerator? _outputDevices;
    private DefaultDeviceChangedEventArgs? _pendingOutputChange;
    private int _deviceRefreshQueued;
    private Task _outputSuspension = Task.CompletedTask;
    private bool _syncingOutputMode;
    private bool _syncingAudioDevices;
    private bool _syncingReplayGain;
    private ReplayGainMode _replayGainMode = ReplayGainMode.Off;
    private double? _activeReplayGainDb;
    private string? _preloadedNextPath;
    private (TrackDetails? Track, bool HasSession, bool Suspended)? _displayedSignal;

    private sealed record AudioDeviceOption(string? Id, string Name);

    private void RefreshAudioDeviceList()
    {
        if (AudioDeviceSelector is null) return;
        _syncingAudioDevices = true;
        try
        {
            var options = LocalPlayer.ListOutputDevices()
                .Select(d => new AudioDeviceOption(d.Id, d.Name))
                .ToArray();
            AudioDeviceSelector.ItemsSource = options;
            AudioDeviceSelector.SelectedItem = options.FirstOrDefault(o =>
                string.Equals(o.Id, _player.PreferredDeviceId, StringComparison.Ordinal)) ?? options.FirstOrDefault();
        }
        finally
        {
            _syncingAudioDevices = false;
        }
    }

    private void RefreshAudioDevicesClicked(object sender, RoutedEventArgs args) => RefreshAudioDeviceList();

    private void SyncReplayGainSelector()
    {
        if (ReplayGainSelector is null) return;
        _syncingReplayGain = true;
        try
        {
            ReplayGainSelector.SelectedIndex = Math.Clamp((int)_replayGainMode, 0, 2);
            UpdateReplayGainStatus();
        }
        finally
        {
            _syncingReplayGain = false;
        }
    }

    private float ComputeReplayGainForPath(string? path)
    {
        if (_replayGainMode == ReplayGainMode.Off || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            _activeReplayGainDb = null;
            return 1.0f;
        }
        try
        {
            using var file = TagLib.File.Create(path, TagLib.ReadStyle.None);
            var tags = AudioFileTags.FromTag(file.Tag);
            var (gainDb, peak) = tags.SelectReplayGain(_replayGainMode);
            _activeReplayGainDb = gainDb;
            return ReplayGain.ComputeLinearGain(gainDb, peak);
        }
        catch (Exception error) when (AudioFileTags.IsReadError(error) || error is COMException)
        {
            _activeReplayGainDb = null;
            return 1.0f;
        }
    }

    private void UpdateReplayGainStatus()
    {
        if (ReplayGainStatus is null) return;
        if (_replayGainMode == ReplayGainMode.Off)
        {
            ReplayGainStatus.Text = "Đang tắt · giữ nguyên 100% biên độ gốc (Bit-perfect).";
        }
        else if (_activeReplayGainDb is { } db)
        {
            string label = _replayGainMode == ReplayGainMode.Album ? "Album Gain" : "Track Gain";
            ReplayGainStatus.Text = $"Đang bù {db:+0.00;-0.00;0.00} dB ({label}).";
        }
        else
        {
            ReplayGainStatus.Text = _openedLyricsTrack is null
                ? "Bật sẵn · tự áp dụng khi phát bài có tag ReplayGain."
                : "Bài đang phát không có tag ReplayGain (giữ 0 dB).";
        }
    }

    private async void ReplayGainSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_syncingReplayGain || _closing || ReplayGainSelector is null) return;
        _replayGainMode = (ReplayGainMode)Math.Clamp(ReplayGainSelector.SelectedIndex, 0, 2);
        string? localPath = _playingDriveName is null
            ? _openedLyricsTrack?.AudioPath : null;
        float linear = await Task.Run(() => ComputeReplayGainForPath(localPath));
        UpdateReplayGainStatus();
        SaveSessionState();
        await RunCommandAsync(() => Task.Run(() => _player.SetReplayGainLinear(linear)));
    }

    private async void AudioDeviceSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_syncingAudioDevices || _busy || _closing) return;
        if (AudioDeviceSelector.SelectedItem is not AudioDeviceOption option) return;
        string? targetId = option.Id;
        await RunCommandAsync(() => Task.Run(() => _player.SetPreferredDevice(targetId)));
        SaveSessionState();
    }

    private void StartWatchingAudioOutput()
    {
        MMDeviceEnumerator? devices = null;
        try
        {
            devices = new MMDeviceEnumerator();
            var notifications = devices.CreateNotificationClient(useSynchronizationContext: false);
            notifications.DefaultDeviceChanged += (_, change) =>
            {
                // This callback runs under a Windows audio lock. The display timer handles the change.
                if (change.Flow == DataFlow.Render && change.Role == Role.Console)
                {
                    Interlocked.Exchange(ref _pendingOutputChange, change);
                }
                QueueAudioDeviceTopologyRefresh();
            };
            notifications.DeviceAdded += (_, _) => QueueAudioDeviceTopologyRefresh();
            notifications.DeviceRemoved += (_, _) => QueueAudioDeviceTopologyRefresh();
            notifications.DeviceStateChanged += (_, _) => QueueAudioDeviceTopologyRefresh();
            _outputDevices = devices;
        }
        catch (COMException exception)
        {
            devices?.Dispose();
            Debug.WriteLine(exception);
        }
    }

    private void QueueAudioDeviceTopologyRefresh()
    {
        if (_closing || Interlocked.Exchange(ref _deviceRefreshQueued, 1) != 0)
        {
            return;
        }

        DispatcherQueue.TryEnqueue(() =>
        {
            Interlocked.Exchange(ref _deviceRefreshQueued, 0);
            if (_closing) return;
            bool clearedDead = _player.ClearDeadPreferredDevice();
            RefreshAudioDeviceList();
            if (clearedDead)
            {
                SaveSessionState();
                if (_player.Track is not null && !_busy)
                {
                    _ = SuspendPlaybackForOutputChangeAsync();
                }
            }
        });
    }

    private async Task UpdatePlaybackDisplayAsync()
    {
        if (_busy || _closing)
        {
            return;
        }

        if (TakeOutputChange())
        {
            await SuspendPlaybackForOutputChangeAsync();
            return;
        }

        if (_player.ConsumeGaplessTransition() is { } gaplessPath)
        {
            _localQueue?.Move(previous: false);
            _preloadedNextPath = null;
            _openedLyricsTrack = LyricsTrack.ForLocalFile(gaplessPath);
            RememberLocalTrack(gaplessPath);
            UpdateTrack();
            RefreshPlayerQueue();
            UpdatePosition();
            return;
        }

        if (UpdatePosition() is not { } snapshot)
        {
            return;
        }
        UpdateListeningStatsTick(snapshot.IsPlaying);

        var interval = TimeSpan.FromMilliseconds(snapshot.IsPlaying && _lyrics is not null &&
            LyricsPaneVisible ? 40 : 150);
        if (_displayTimer.Interval != interval) _displayTimer.Interval = interval;

        if (snapshot.IsPlaying && _localQueue is not null && !_repeatTrack && !_sleepAtTrackEnd &&
            _player.Track is { } currentTrack &&
            (currentTrack.Duration - snapshot.Position) <= TimeSpan.FromSeconds(5))
        {
            if (_localQueue.Peek(previous: false) is { } nextTrack &&
                !string.Equals(_preloadedNextPath, nextTrack.Path, StringComparison.OrdinalIgnoreCase))
            {
                _preloadedNextPath = nextTrack.Path;
                string nextPath = nextTrack.Path;
                _ = Task.Run(() => _player.PreloadNext(nextPath));
            }
        }

        if (snapshot.ReachedEnd)
        {
            if (_sleepAtTrackEnd)
            {
                _sleepAtTrackEnd = false;
                UpdateSleepTimerDisplay();
                return;
            }
            await MovePlaybackAsync(previous: false, completion: snapshot);
        }
    }

    private bool TakeOutputChange() => Interlocked.Exchange(ref _pendingOutputChange, null) is { } change &&
        _player.PreferredDeviceId is null && _player.IsOutputDifferentFrom(change.DeviceId);

    private void StartOpenedPlayback(string? automaticOutput, bool outputSuspended)
    {
        var pendingOutput = Volatile.Read(ref _pendingOutputChange);
        if (automaticOutput is not null && (outputSuspended || _player.IsOutputDifferentFrom(automaticOutput) ||
            pendingOutput is not null && _player.IsOutputDifferentFrom(pendingOutput.DeviceId)))
        {
            _player.SuspendOutput();
        }
        else
        {
            _player.SetPlaying(true);
        }
    }

    private Task SuspendPlaybackForOutputChangeAsync()
    {
        TimeSpan? pendingSeek = _seekTimer.IsRunning ? TimeSpan.FromSeconds(Timeline.Value) : null;
        _outputSuspension = RunCommandAsync(() => Task.Run(() => _player.SuspendOutput(pendingSeek)));
        return _outputSuspension;
    }

    private void OpenSignalPathClicked(object sender, RoutedEventArgs args) => OpenPlayerInformation(sender, NowSignalTab);

    private void ToggleOutputModeClicked(object sender, RoutedEventArgs args)
    {
        if (_busy || _closing || _driveCancellation is not null) return;
        SetOutputPreference(!_player.PreferExclusive);
    }

    private void ShowAudioDetailsClicked(object sender, RoutedEventArgs args)
    {
        if (_player.Track is not { } track || sender is not FrameworkElement anchor) return;

        var signal = AudioSignalPath.Describe(track, _player.HasPlaybackSession, _player.IsOutputSuspended);
        string? filePath = _playingDriveName is null ? _openedLyricsTrack?.AudioPath : null;
        long? fileBytes = filePath is not null && File.Exists(filePath) ? new FileInfo(filePath).Length : null;
        int? bitrateKbps = null;
        if (fileBytes is { } bytes && track.Duration.TotalSeconds > 0.5)
        {
            bitrateKbps = (int)Math.Round(bytes * 8.0 / track.Duration.TotalSeconds / 1000.0);
        }
        string channels = track.Source.Channels switch
        {
            1 => "1 kênh (Mono)",
            2 => "2 kênh (Stereo)",
            _ => $"{track.Source.Channels} kênh"
        };

        var root = new StackPanel { Spacing = 10, Width = 336 };

        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.Children.Add(new TextBlock
        {
            Text = "Chi tiết chất lượng âm thanh",
            FontSize = 14.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!string.IsNullOrWhiteSpace(track.Source.QualityBadge))
        {
            var badge = new Border
            {
                Padding = new Thickness(8, 2, 8, 2),
                CornerRadius = new CornerRadius(6),
                Background = GetThemeBrush("AureliaGlassPillBrush"),
                BorderBrush = GetThemeBrush("AureliaBorderBrush"),
                BorderThickness = new Thickness(1),
                Child = new TextBlock
                {
                    Text = track.Source.QualityBadge,
                    FontSize = 11,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = GetThemeBrush("AureliaAccentBrush")
                }
            };
            Grid.SetColumn(badge, 1);
            headerGrid.Children.Add(badge);
        }
        root.Children.Add(headerGrid);

        void AddRow(Panel host, string label, string value, bool accent = false)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 12,
                Foreground = GetThemeBrush("AureliaMutedBrush")
            });
            var val = new TextBlock
            {
                Text = value,
                FontSize = 12.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = GetThemeBrush(accent ? "AureliaAccentBrush" : "AureliaTextBrush"),
                TextWrapping = TextWrapping.Wrap,
                HorizontalTextAlignment = TextAlignment.Right
            };
            Grid.SetColumn(val, 1);
            row.Children.Add(val);
            host.Children.Add(row);
        }

        var specsCard = new Border
        {
            Padding = new Thickness(11, 9, 11, 9),
            CornerRadius = new CornerRadius(10),
            Background = GetThemeBrush("AureliaRailBrush"),
            BorderBrush = GetThemeBrush("AureliaBorderBrush"),
            BorderThickness = new Thickness(1)
        };
        var specsStack = new StackPanel { Spacing = 6 };
        AddRow(specsStack, "Định dạng", track.Source.Encoding, accent: true);
        AddRow(specsStack, "Độ phân giải", $"{track.Source.BitsPerSample} bit / {track.Source.SampleRate / 1000d:0.###} kHz");
        AddRow(specsStack, "Kênh âm thanh", channels);
        if (bitrateKbps is { } kbps)
        {
            AddRow(specsStack, "Bitrate", $"{kbps:N0} kbps");
        }
        if (fileBytes is { } size)
        {
            double mb = size / (1024d * 1024d);
            AddRow(specsStack, "Dung lượng", $"{mb:0.##} MB · {FormatTime(track.Duration)}");
        }
        else
        {
            AddRow(specsStack, "Thời lượng", FormatTime(track.Duration));
        }
        specsCard.Child = specsStack;
        root.Children.Add(specsCard);

        var signalCard = new Border
        {
            Padding = new Thickness(11, 9, 11, 9),
            CornerRadius = new CornerRadius(10),
            Background = GetThemeBrush("AureliaRailBrush"),
            BorderBrush = GetThemeBrush("AureliaBorderBrush"),
            BorderThickness = new Thickness(1)
        };
        var signalStack = new StackPanel { Spacing = 5 };
        signalStack.Children.Add(new TextBlock
        {
            Text = signal.Title,
            FontSize = 12.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = GetThemeBrush(signal.Status switch
            {
                AudioSignalStatus.MatchingPcm => "AureliaSignalGoodBrush",
                AudioSignalStatus.Dsp => "AureliaSignalDspBrush",
                AudioSignalStatus.Resampled or AudioSignalStatus.Suspended => "AureliaSignalWarningBrush",
                _ => "AureliaTextBrush"
            })
        });
        foreach (var step in signal.Steps)
        {
            signalStack.Children.Add(new TextBlock
            {
                Text = $"• {step.Title}: {step.Detail}",
                FontSize = 11.5,
                Foreground = GetThemeBrush("AureliaMutedBrush"),
                TextWrapping = TextWrapping.Wrap
            });
        }
        signalCard.Child = signalStack;
        root.Children.Add(signalCard);

        if (!string.IsNullOrWhiteSpace(filePath))
        {
            root.Children.Add(new TextBlock
            {
                Text = filePath,
                FontSize = 11,
                Foreground = GetThemeBrush("AureliaMutedBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
        }

        var flyout = new Flyout
        {
            Content = root,
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.TopEdgeAlignedRight
        };

        if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
        {
            var inspectBox = new StackPanel { Spacing = 6 };
            var inspectBtn = new Button
            {
                Content = "Kiểm tra Lossless thật (FFT)",
                HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(8)
            };
            inspectBtn.Click += async (_, _) =>
            {
                inspectBtn.IsEnabled = false;
                inspectBtn.Content = "Đang phân tích phổ tần…";
                try
                {
                    var report = await Task.Run(() => AudioSpectrumInspector.Analyze(filePath));
                    inspectBox.Children.Clear();
                    inspectBox.Children.Add(new TextBlock
                    {
                        Text = report.Verdict,
                        FontSize = 12,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                        Foreground = GetThemeBrush(report.LikelyUpscaled ? "AureliaSignalWarningBrush" : "AureliaSignalGoodBrush")
                    });
                    inspectBox.Children.Add(new TextBlock
                    {
                        Text = $"Peak: {report.PeakDb:0.0} dBFS · Cắt dải: ~{report.CutoffKhz:0.#} kHz · {report.SampleRate / 1000d:0.#} kHz",
                        FontSize = 11,
                        FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Consolas"),
                        Foreground = GetThemeBrush("AureliaMutedBrush")
                    });
                    var barsGrid = new Grid { Height = 44, ColumnSpacing = 3, Margin = new Thickness(0, 2, 0, 0) };
                    for (int b = 0; b < report.NormalizedBands.Length; b++)
                    {
                        barsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        var bar = new Border
                        {
                            Height = Math.Max(4, 42 * report.NormalizedBands[b]),
                            VerticalAlignment = VerticalAlignment.Bottom,
                            CornerRadius = new CornerRadius(3, 3, 1, 1),
                            Background = GetThemeBrush(report.LikelyUpscaled && b >= 8 ? "AureliaSignalWarningBrush" : "AureliaAccentBrush")
                        };
                        Grid.SetColumn(bar, b);
                        barsGrid.Children.Add(bar);
                    }
                    inspectBox.Children.Add(barsGrid);
                }
                catch (Exception ex)
                {
                    inspectBtn.Content = $"Lỗi phân tích: {ex.Message}";
                }
            };
            inspectBox.Children.Add(inspectBtn);
            root.Children.Add(inspectBox);
        }

        var openAudioBtn = new Button
        {
            Content = "Mở cài đặt Âm thanh & EQ",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(8)
        };
        openAudioBtn.Click += (_, _) =>
        {
            flyout.Hide();
            ShowSection(AudioSection);
        };
        root.Children.Add(openAudioBtn);
        flyout.ShowAt(anchor);
    }

    private void PreferExclusiveClicked(object sender, RoutedEventArgs args) =>
        SetOutputPreference(ExclusiveCheck.IsChecked == true);

    private void SignalOutputModeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_syncingOutputMode && sender is ComboBox { IsEnabled: true, SelectedIndex: >= 0 } options)
        {
            SetOutputPreference(options.SelectedIndex == 1);
        }
    }

    private async void SetOutputPreference(bool preferExclusive)
    {
        _player.SetPreferExclusive(preferExclusive);
        SaveSessionState();
        bool ready = !_closing && !_busy && _driveCancellation is null;
        UpdateOutputModeControls(ready);
        if (ready && _player.Track is not null && !_player.IsOutputSuspended &&
            _player.HasPlaybackSession && _player.IsOutputModeChangePending)
        {
            await RunCommandAsync(() => Task.Run(_player.ApplyOutputMode));
            if (!_closing)
            {
                UpdateOutputModeControls(!_closing && !_busy && _driveCancellation is null);
            }
        }
        else if (!_closing)
        {
            _displayedSignal = null;
            UpdateSignalPath(_player.Track);
        }
    }

    private async Task RecoverExclusiveRuntimeErrorAsync(Exception error)
    {
        int? code = (error as COMException)?.HResult;
        await RunCommandAsync(() => Task.Run(() => _player.FallbackToSharedFromExclusiveError(code)));
    }

    private void UpdateOutputModeControls(bool ready)
    {
        _syncingOutputMode = true;
        try
        {
            AudioOutputButton.IsEnabled = ready;
            SignalProbeButton.IsEnabled = ready;
            PlayerSignalButton.IsEnabled = ready;
            ExclusiveCheck.IsEnabled = ready;
            SignalModeSelector.IsEnabled = ready;
            ExclusiveCheck.IsChecked = _player.PreferExclusive;
            SignalModeSelector.SelectedIndex = _player.PreferExclusive ? 1 : 0;
        }
        finally
        {
            _syncingOutputMode = false;
        }
        bool pending = _player.IsOutputModeChangePending;
        if (pending)
        {
            string message = _player.PreferExclusive
                ? "Aurelia sẽ thử Exclusive khi phát tiếp sau khi tạm dừng hoặc mở bài khác. Nếu thiết bị từ chối, Aurelia dùng Shared."
                : "Aurelia sẽ dùng tùy chọn Shared khi phát tiếp sau khi tạm dừng hoặc mở bài khác.";
            SignalPendingMode.Message = message;
            ExclusiveStatus.Text = message;
        }
        SignalPendingMode.IsOpen = pending;
        ExclusiveStatus.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSignalPath(TrackDetails? track)
    {
        var state = (track, _player.HasPlaybackSession, _player.IsOutputSuspended);
        if (_displayedSignal == state)
        {
            return;
        }
        _displayedSignal = state;

        var path = AudioSignalPath.Describe(state.track, state.HasPlaybackSession, state.IsOutputSuspended);
        SignalSummary.Title = path.Title;
        SignalSummary.Message = path.Detail;
        SignalSummary.Severity = path.Status switch
        {
            AudioSignalStatus.Resampled or AudioSignalStatus.Suspended => InfoBarSeverity.Warning,
            AudioSignalStatus.MatchingPcm => InfoBarSeverity.Success,
            _ => InfoBarSeverity.Informational
        };
        SignalHiRes.Visibility = path.HiRes ? Visibility.Visible : Visibility.Collapsed;
        SignalFallback.Message = path.Fallback ?? "";
        SignalFallback.IsOpen = path.Fallback is not null;
        SignalSteps.ItemsSource = path.Steps;
        PlayerOutputMode.Text = state.track is null
            ? (_player.PreferExclusive ? "Exclusive" : "Shared")
            : !state.HasPlaybackSession && _player.PreferExclusive != (state.track.OutputMode == PlaybackMode.Exclusive)
                ? (_player.PreferExclusive ? "Exclusive" : "Shared")
                : path.ChipLabel;
        SignalGoodIcon.Visibility = path.Status == AudioSignalStatus.MatchingPcm ? Visibility.Visible : Visibility.Collapsed;
        SignalDspIcon.Visibility = path.Status == AudioSignalStatus.Dsp ? Visibility.Visible : Visibility.Collapsed;
        SignalWarningIcon.Visibility = path.Status is AudioSignalStatus.Resampled or AudioSignalStatus.Suspended ? Visibility.Visible : Visibility.Collapsed;
        SignalNeutralIcon.Visibility = SignalGoodIcon.Visibility == Visibility.Visible || SignalDspIcon.Visibility == Visibility.Visible ||
            SignalWarningIcon.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        string toggleTarget = _player.PreferExclusive ? "WASAPI Shared" : "WASAPI Exclusive (Bit-perfect)";
        ToolTipService.SetToolTip(PlayerSignalButton, $"Bấm để chuyển sang {toggleTarget} · {path.Detail}");
        AutomationProperties.SetName(PlayerSignalButton, $"Chế độ {PlayerOutputMode.Text}. Bấm để chuyển sang {toggleTarget}");
        FormatDetails.Text = string.Join('\n', path.Steps.Select(step => $"{step.Title} · {step.Detail}"));

        string deviceName = state.track?.OutputDeviceName ?? "Thiết bị mặc định của Windows";
        SidebarDeviceName.Text = deviceName;
        AudioCardDeviceName.Text = deviceName;
        SidebarOutputMode.Text = state.track is not null
            ? $"{path.ChipLabel} · {state.track.Source.BitsPerSample}/{state.track.Source.SampleRate / 1000d:0.#}"
            : path.ChipLabel;
        AudioCardSignalStatus.Text = $"{path.Title} · {path.Detail}";
        string dotBrushKey = path.Status switch
        {
            AudioSignalStatus.MatchingPcm => "AureliaSignalGoodBrush",
            AudioSignalStatus.Dsp => "AureliaSignalDspBrush",
            AudioSignalStatus.Resampled or AudioSignalStatus.Suspended => "AureliaSignalWarningBrush",
            _ => "AureliaMutedBrush"
        };
        var dotBrush = GetThemeBrush(dotBrushKey);
        SidebarSignalDot.Fill = dotBrush;
        if (MiniSignalDot is not null) MiniSignalDot.Fill = dotBrush;
        if (MiniSignalButton is not null)
        {
            ToolTipService.SetToolTip(MiniSignalButton, $"{PlayerOutputMode.Text} · Bấm để chuyển sang {toggleTarget}");
        }
        SyncTrayPopover();
    }

    private async void AudioOutputClicked(object sender, RoutedEventArgs args)
    {
        if (_busy || _closing || _driveCancellation is not null || Content.XamlRoot is not { } root)
        {
            return;
        }

        var details = new TextBlock
        {
            Text = "Đang kiểm tra thiết bị phát mặc định…",
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        var dialog = new ContentDialog
        {
            Title = "Đầu ra âm thanh",
            XamlRoot = root,
            RequestedTheme = Shell.RequestedTheme,
            Content = new ScrollViewer { Content = details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            CloseButtonText = "Đóng",
            DefaultButton = ContentDialogButton.Close
        };
        bool closed = false;
        dialog.Closed += (_, _) => closed = true;
        dialog.Opened += async (_, _) =>
        {
            string result;
            try
            {
                AudioOutputReport report = await Task.Run(AudioOutputDiagnostics.ReadDefault);
                var formats = report.ExclusiveFormats.Select(row => AudioSignalPath.Format(row.Input) + " → " +
                    (row.Output is { } output ? AudioSignalPath.Format(output) : "Không có định dạng tương thích"));
                result = $"Thiết bị mặc định · {report.DeviceName ?? "Không rõ tên"}\n" +
                    $"Bộ trộn Shared · {AudioSignalPath.Format(report.SharedMix)}\n\n" +
                    $"Định dạng Exclusive do Windows báo\n{string.Join('\n', formats)}";
            }
            catch (Exception exception) when (exception is COMException or InvalidOperationException or NotSupportedException)
            {
                result = $"Không đọc được thông tin đầu ra. Kiểm tra mục Âm thanh của Windows. (0x{exception.HResult:X8})";
            }

            if (!closed && !_closing)
            {
                details.Text = result;
            }
        };

        await dialog.ShowAsync();
    }
}
