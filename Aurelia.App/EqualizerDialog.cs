using System.Globalization;
using System.Text;
using Aurelia.Audio;
using Microsoft.Data.Sqlite;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;

namespace Aurelia.App;

internal sealed partial class EqualizerDialog : ContentDialog
{
    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");
    private static readonly string[] FilterLabels = ["Đỉnh (PK)", "Bass (LSC)", "Treble (HSC)"];
    private readonly WindowId _windowId;
    private readonly EqPresetStore _store;
    private readonly EqAudition? _audition;
    private readonly Func<ParametricEqualizer, HeadphonePreset?, Task> _apply;
    private readonly ContentControl _panel;
    private readonly ScrollViewer _scroll;
    private readonly InfoBar _notice = new() { IsClosable = true };
    private readonly ComboBox _presets = new() { Header = "Preset đã lưu", PlaceholderText = "Chọn preset", DisplayMemberPath = nameof(EqPreset.Name) };
    private readonly TextBox _name = new() { Header = "Tên preset", MaxLength = 80 };
    private readonly Button _save = new() { Content = "Lưu preset" };
    private readonly Button _add = new() { Content = "Thêm dải" };
    private readonly TextBox _preamp = NumberField("Tiền khuếch đại (dB)");
    private readonly StackPanel _bandsPanel = new() { Spacing = 10 };
    private readonly List<BandFields> _bands = [];
    private bool _working;
    private bool _updatingPresets;

    public EqualizerDialog(WindowId windowId, EqPresetStore store, ParametricEqualizer settings, HeadphonePreset? source,
        EqAudition? audition, Func<Task>? togglePlayback, Func<ParametricEqualizer, HeadphonePreset?, Task> apply)
    {
        _windowId = windowId;
        _store = store;
        _audition = audition;
        _apply = apply;

        Title = "EQ tham số";
        PrimaryButtonText = "Áp dụng";
        CloseButtonText = "Đóng";
        DefaultButton = ContentDialogButton.Primary;

        var import = new Button { Content = "Nhập .txt" };
        var export = new Button { Content = "Xuất .txt" };
        var fileButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        fileButtons.Children.Add(import);
        fileButtons.Children.Add(export);

        var saveRow = new Grid { ColumnSpacing = 8 };
        saveRow.ColumnDefinitions.Add(new ColumnDefinition());
        saveRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _save.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(_save, 1);
        saveRow.Children.Add(_name);
        saveRow.Children.Add(_save);

        var content = new StackPanel { Spacing = 10, MinWidth = 300 };
        _presets.HorizontalAlignment = HorizontalAlignment.Stretch;
        UIElement[] elements = [_notice, CreateHeadphonePicker(), CreateAuditionPanel(togglePlayback), _sourceLink,
            _presets, saveRow, fileButtons, _preamp, _bandsPanel, _add];
        foreach (UIElement element in elements)
        {
            content.Children.Add(element);
        }
        _scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _panel = new ContentControl { Content = _scroll, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Content = _panel;

        LoadDraft(settings, source);
        Opened += async (_, _) => await RunIoAsync(() => RefreshPresetsAsync());
        Closing += OnDialogClosing;
        PrimaryButtonClick += OnApplyClicked;
        _presets.SelectionChanged += (_, _) => LoadSelectedPreset();
        _name.TextChanged += (_, _) => UpdateSaveLabel();
        _save.Click += async (_, _) => await SavePresetAsync();
        import.Click += async (_, _) => await RunIoAsync(ImportAsync);
        export.Click += async (_, _) => await ExportAsync();
        _add.Click += (_, _) =>
        {
            AddBand(new EqBand(1000, 0, 1));
            _bands[^1].Frequency.Focus(FocusState.Programmatic);
        };
    }

    private async Task RefreshPresetsAsync(string? selectedName = null)
    {
        var presets = await Task.Run(_store.ReadAll);
        _updatingPresets = true;
        _presets.ItemsSource = presets;
        _presets.SelectedItem = selectedName is null ? null : presets.FirstOrDefault(preset =>
            EqPresetStore.NameKey(preset.Name) == EqPresetStore.NameKey(selectedName));
        _presets.IsEnabled = presets.Count > 0;
        _updatingPresets = false;
        UpdateSaveLabel();
    }

    private void LoadSelectedPreset()
    {
        UpdateSaveLabel();
        if (_updatingPresets || _presets.SelectedItem is not EqPreset preset)
        {
            return;
        }

        try
        {
            LoadDraft(EqPresetText.Parse(preset.Text), AutoEqCatalog.ReadSource(preset.Text));
            _name.Text = preset.Name;
            _notice.IsOpen = false;
        }
        catch (InvalidDataException exception)
        {
            _presets.SelectedItem = null;
            Report($"Không đọc được preset đã lưu. {exception.Message}", InfoBarSeverity.Error);
        }
    }

    private async Task SavePresetAsync()
    {
        if (ReadFields() is not { } settings)
        {
            return;
        }

        string name;
        try
        {
            name = EqPresetStore.NormalizeName(_name.Text);
        }
        catch (ArgumentException exception)
        {
            Report(exception.Message, InfoBarSeverity.Error);
            _name.Focus(FocusState.Programmatic);
            return;
        }

        bool update = CanUpdate;
        HeadphonePreset? source = _draftSource;
        await RunIoAsync(async () =>
        {
            if (!await Task.Run(() => _store.Save(name, settings, update, source)))
            {
                await RefreshPresetsAsync();
                Report(update ? "Preset này không còn trong thư viện." : "Tên này đã được dùng. Đổi tên hoặc chọn preset đó để cập nhật.",
                    InfoBarSeverity.Error);
                return;
            }

            await RefreshPresetsAsync(name);
            Report("Đã lưu preset.", InfoBarSeverity.Success);
        });
    }

    private async Task ImportAsync()
    {
        var picker = new FileOpenPicker(_windowId);
        picker.FileTypeFilter.Add(".txt");
        if (await picker.PickSingleFileAsync() is { } file)
        {
            string text = await Task.Run(() => EqPresetText.ReadFileText(file.Path));
            string fileName = Path.GetFileNameWithoutExtension(file.Path);
            var settings = EqPresetText.Parse(text);
            LoadDraft(settings, AutoEqCatalog.ReadSource(text));
            _presets.SelectedItem = null;
            _name.Text = fileName.Length <= _name.MaxLength ? fileName : string.Empty;
            Report($"Đã nhập {settings.Bands.Count} dải vào bộ chỉnh.", InfoBarSeverity.Success);
        }
    }

    private async Task ExportAsync()
    {
        if (ReadFields() is not { } settings)
        {
            return;
        }

        HeadphonePreset? source = _draftSource;
        await RunIoAsync(async () =>
        {
            var picker = new FileSavePicker(_windowId) { SuggestedFileName = "Aurelia-ParametricEQ", DefaultFileExtension = ".txt" };
            picker.FileTypeChoices.Add("Preset EQ", [".txt"]);
            if (await picker.PickSaveFileAsync() is { } file)
            {
                await WriteExportAsync(file.Path, AutoEqCatalog.Format(settings, source));
                Report("Đã xuất preset .txt.", InfoBarSeverity.Success);
            }
        });
    }

    private static async Task WriteExportAsync(string path, string text)
    {
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".aurelia-{Guid.NewGuid():N}.tmp");
        try
        {
            await File.WriteAllTextAsync(temporary, text);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private bool CanUpdate => _presets.SelectedItem is EqPreset selected &&
        EqPresetStore.NameKey(_name.Text) == EqPresetStore.NameKey(selected.Name);

    private void UpdateSaveLabel() => _save.Content = CanUpdate ? "Cập nhật preset" : "Lưu preset";

    private async Task RunIoAsync(Func<Task> action)
    {
        if (_working)
        {
            return;
        }

        _working = true;
        _panel.IsEnabled = false;
        IsPrimaryButtonEnabled = false;
        try
        {
            await action();
        }
        catch (InvalidDataException exception)
        {
            Report(exception.Message, InfoBarSeverity.Error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException or DecoderFallbackException or System.Runtime.InteropServices.COMException)
        {
            Report("Không thể đọc hoặc lưu preset. Hãy thử lại hoặc chọn file khác.", InfoBarSeverity.Error);
        }
        finally
        {
            _working = false;
            _panel.IsEnabled = true;
            IsPrimaryButtonEnabled = true;
        }
    }

    private void Report(string text, InfoBarSeverity severity)
    {
        _notice.Severity = severity;
        _notice.Message = text;
        _notice.IsOpen = true;
        _scroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void LoadFields(ParametricEqualizer settings)
    {
        _preamp.Text = settings.PreampDb.ToString(CultureInfo.CurrentCulture);
        _bands.Clear();
        _bandsPanel.Children.Clear();
        foreach (EqBand band in settings.Bands)
        {
            AddBand(band);
        }
        _add.IsEnabled = _bands.Count < ParametricEqualizer.MaxBands;
    }

    private void AddBand(EqBand band)
    {
        if (_bands.Count >= ParametricEqualizer.MaxBands)
        {
            return;
        }

        var fields = new BandFields(band);
        fields.Remove.Click += (_, _) =>
        {
            int index = _bands.IndexOf(fields);
            _bands.RemoveAt(index);
            _bandsPanel.Children.RemoveAt(index);
            for (int next = index; next < _bands.Count; next++)
            {
                _bands[next].SetNumber(next + 1);
            }
            _add.IsEnabled = true;
            if (index < _bands.Count)
            {
                _bands[index].Filter.Focus(FocusState.Programmatic);
            }
            else
            {
                _add.Focus(FocusState.Programmatic);
            }
        };
        _bands.Add(fields);
        fields.SetNumber(_bands.Count);
        _bandsPanel.Children.Add(fields.Layout);
        _add.IsEnabled = _bands.Count < ParametricEqualizer.MaxBands;
    }

    private ParametricEqualizer? ReadFields()
    {
        try
        {
            return new ParametricEqualizer(ReadNumber(_preamp), _bands.Select(fields => new EqBand(
                ReadNumber(fields.Frequency), ReadNumber(fields.Gain), ReadNumber(fields.Q), (EqFilterType)fields.Filter.SelectedIndex)));
        }
        catch (ArgumentOutOfRangeException)
        {
            Report("Nhập tiền khuếch đại từ -24 đến 0 dB, tần số từ 20 đến 20000 Hz, " +
                $"mức chỉnh từ {ParametricEqualizer.MinGainDb} đến +{ParametricEqualizer.MaxGainDb} dB và Q từ 0,1 đến 10.",
                InfoBarSeverity.Error);
            return null;
        }
    }

    private static TextBox NumberField(string header) => new()
    {
        Header = header,
        InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Number) } }
    };

    private static float ReadNumber(TextBox field)
    {
        string text = field.Text.Replace('−', '-');
        const NumberStyles style = NumberStyles.Float;
        return float.TryParse(text, style, CultureInfo.CurrentCulture, out float value) ||
            float.TryParse(text, style, Vietnamese, out value) ||
            float.TryParse(text, style, CultureInfo.InvariantCulture, out value) ? value : float.NaN;
    }

    private sealed class BandFields
    {
        public StackPanel Layout { get; } = new() { Spacing = 4 };
        public ComboBox Filter { get; } = new() { ItemsSource = FilterLabels };
        public Button Remove { get; } = new() { Content = "Bỏ dải" };
        public TextBox Frequency { get; } = NumberField("Tần số (Hz)");
        public TextBox Gain { get; } = NumberField("Mức chỉnh (dB)");
        public TextBox Q { get; } = NumberField("Q");
        private readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center };

        public BandFields(EqBand band)
        {
            Filter.SelectedIndex = (int)band.Type;
            Frequency.Text = band.FrequencyHz.ToString(CultureInfo.CurrentCulture);
            Gain.Text = band.GainDb.ToString(CultureInfo.CurrentCulture);
            Q.Text = band.Q.ToString(CultureInfo.CurrentCulture);

            var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            header.Children.Add(_label);
            header.Children.Add(Filter);
            header.Children.Add(Remove);
            Layout.Children.Add(header);

            var row = new Grid { ColumnSpacing = 8 };
            TextBox[] columns = [Frequency, Gain, Q];
            for (int index = 0; index < columns.Length; index++)
            {
                row.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(columns[index], index);
                row.Children.Add(columns[index]);
            }
            Layout.Children.Add(row);
        }

        public void SetNumber(int number)
        {
            _label.Text = $"Dải {number}";
            AutomationProperties.SetName(Filter, $"Dải {number}, loại bộ lọc");
            AutomationProperties.SetName(Remove, $"Bỏ dải {number}");
            AutomationProperties.SetName(Frequency, $"Dải {number}, {Frequency.Header}");
            AutomationProperties.SetName(Gain, $"Dải {number}, {Gain.Header}");
            AutomationProperties.SetName(Q, $"Dải {number}, {Q.Header}");
        }
    }
}
