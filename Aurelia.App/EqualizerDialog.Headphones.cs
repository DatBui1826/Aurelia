using Aurelia.Audio;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Aurelia.App;

internal sealed partial class EqualizerDialog
{
    private readonly HyperlinkButton _sourceLink = new() { Visibility = Visibility.Collapsed };
    private readonly Button _listenA = new() { Content = "Nghe A", IsEnabled = false };
    private readonly Button _listenB = new() { Content = "Nghe B" };
    private readonly TextBlock _auditionStatus = new() { Text = "A · EQ ban đầu", TextWrapping = TextWrapping.Wrap };
    private HeadphonePreset? _draftSource;

    private Expander CreateHeadphonePicker()
    {
        var search = new TextBox { PlaceholderText = "Ví dụ Truthear Hexa", Header = "Tìm mẫu tai nghe" };
        var models = new ComboBox
        {
            PlaceholderText = "Chọn đúng mẫu và biến thể",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            DisplayMemberPath = nameof(HeadphonePreset.Label),
            MaxDropDownHeight = 230
        };
        AutomationProperties.SetName(models, "Mẫu tai nghe và nguồn đo");
        var load = new Button { Content = "Nạp preset", IsEnabled = false };
        var noMatch = new TextBlock { Text = "Chưa có mẫu khớp trong danh mục.", Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(noMatch, AutomationLiveSetting.Polite);
        var more = new HyperlinkButton { Content = "Tìm mẫu khác trên AutoEq", NavigateUri = new Uri("https://autoeq.app/") };
        var panel = new StackPanel { Spacing = 6 };
        foreach (UIElement element in new UIElement[] { search, models, noMatch, load, more })
        {
            panel.Children.Add(element);
        }

        void RefreshMatches()
        {
            try
            {
                var matches = AutoEqCatalog.Search(search.Text);
                models.ItemsSource = matches;
                models.SelectedIndex = matches.Count == 1 ? 0 : -1;
                models.IsEnabled = matches.Count > 0;
                noMatch.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception exception) when (exception is InvalidDataException or System.Text.Json.JsonException)
            {
                models.IsEnabled = false;
                noMatch.Text = "Không đọc được danh mục tích hợp.";
                noMatch.Visibility = Visibility.Visible;
            }
        }

        models.SelectionChanged += (_, _) => load.IsEnabled = models.SelectedItem is HeadphonePreset;
        search.TextChanged += (_, _) => RefreshMatches();
        var picker = new Expander { Header = "Preset theo mẫu tai nghe", HorizontalContentAlignment = HorizontalAlignment.Stretch, Content = panel };
        picker.Expanding += (_, _) => RefreshMatches();
        load.Click += (_, _) =>
        {
            if (models.SelectedItem is HeadphonePreset preset)
            {
                LoadDraft(preset.Settings, preset);
                _presets.SelectedItem = null;
                _name.Text = preset.Model;
                _notice.IsOpen = false;
                picker.IsExpanded = false;
                if (_audition is not null)
                {
                    _listenB.Focus(FocusState.Programmatic);
                }
            }
        };
        return picker;
    }

    private StackPanel CreateAuditionPanel(Func<Task>? togglePlayback)
    {
        var panel = new StackPanel { Spacing = 4 };
        if (_audition is not { } audition || togglePlayback is null)
        {
            panel.Visibility = Visibility.Collapsed;
            return panel;
        }

        var playback = new Button { Content = "Phát / Tạm dừng" };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        buttons.Children.Add(_listenA);
        buttons.Children.Add(_listenB);
        buttons.Children.Add(playback);
        panel.Children.Add(buttons);
        panel.Children.Add(_auditionStatus);
        AutomationProperties.SetLiveSetting(_auditionStatus, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_listenA, "Nghe A, EQ ban đầu");
        AutomationProperties.SetName(_listenB, "Nghe B, EQ đang chỉnh");

        _listenA.Click += async (_, _) =>
        {
            if (await TryAudioAsync(audition.RestoreAsync, "Không thể trở về EQ ban đầu."))
            {
                _listenA.IsEnabled = false;
                _auditionStatus.Text = "A · EQ ban đầu";
            }
        };
        _listenB.Click += async (_, _) =>
        {
            if (ReadFields() is { } settings &&
                await TryAudioAsync(() => audition.ListenAsync(settings), "Không thể nghe thử EQ đang chỉnh."))
            {
                _listenA.IsEnabled = true;
                _auditionStatus.Text = "B · EQ vừa nghe thử";
            }
        };
        playback.Click += async (_, _) => await TryAudioAsync(togglePlayback, "Không thể đổi trạng thái phát.");
        return panel;
    }

    private void LoadDraft(ParametricEqualizer settings, HeadphonePreset? source)
    {
        LoadFields(settings);
        _draftSource = source;
        _sourceLink.Visibility = source is null ? Visibility.Collapsed : Visibility.Visible;
        if (source is not null)
        {
            _sourceLink.NavigateUri = source.Source;
            _sourceLink.Content = $"AutoEq · {source.Measurement}";
        }
    }

    private async void OnApplyClicked(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_working || ReadFields() is not { } settings)
        {
            args.Cancel = true;
            return;
        }

        var deferral = args.GetDeferral();
        try
        {
            args.Cancel = !await TryAudioAsync(() => _apply(settings, _draftSource), "Không thể áp dụng EQ.");
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async void OnDialogClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        if (_working)
        {
            args.Cancel = true;
            return;
        }
        if (args.Result == ContentDialogResult.Primary || _audition?.Draft is null)
        {
            return;
        }

        var deferral = args.GetDeferral();
        try
        {
            args.Cancel = !await TryAudioAsync(_audition.RestoreOnCloseAsync, "Không thể trở về EQ ban đầu. Kiểm tra thiết bị âm thanh rồi thử lại.");
        }
        finally
        {
            deferral.Complete();
        }
    }

    public void ReportPlaybackError(string message) => Report(message, InfoBarSeverity.Error);

    private async Task<bool> TryAudioAsync(Func<Task> action, string error)
    {
        bool completed = false;
        await RunIoAsync(async () =>
        {
            try
            {
                await action();
                _notice.IsOpen = false;
                completed = true;
            }
            catch (Exception exception)
            {
                Report($"{error} ({exception.GetType().Name})", InfoBarSeverity.Error);
            }
        });
        return completed;
    }
}
