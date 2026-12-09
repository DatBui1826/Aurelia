using System.Globalization;
using Aurelia.Audio;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace Aurelia.App;

internal sealed partial class EqualizerDialog
{
    private const int ReferenceSampleRate = 48000;
    private readonly CheckBox _autoPreamp = new() { Content = "Preamp tự động", VerticalAlignment = VerticalAlignment.Bottom };
    private readonly EqualizerResponseGraph _graph = new();
    private readonly TextBlock _responseSummary = new() { FontSize = 12, MaxLines = 2, TextWrapping = TextWrapping.Wrap, Height = 35 };
    private readonly TextBlock _clipWarning = new() { FontSize = 12, MaxLines = 2, TextWrapping = TextWrapping.Wrap, Height = 35 };
    private Func<int?> _sampleRate = null!;
    private DispatcherQueueTimer _responseTimer = null!;
    private bool _loadingFields;
    private string _manualPreamp = string.Empty;
    private int _measuredSampleRate;
    private IReadOnlyList<EqBand> _measuredBands = [];
    private EqFrequencyResponse? _response;

    private Grid CreatePreampRow()
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_autoPreamp, 1);
        row.Children.Add(_preamp);
        row.Children.Add(_autoPreamp);
        return row;
    }

    private void InitializeResponse(Func<int?> sampleRate)
    {
        _sampleRate = sampleRate;
        _responseTimer = DispatcherQueue.CreateTimer();
        _responseTimer.Interval = TimeSpan.FromMilliseconds(60);
        _responseTimer.IsRepeating = false;
        _responseTimer.Tick += (_, _) => RefreshResponse();
        Closed += (_, _) => _responseTimer.Stop();

        AutomationProperties.SetName(_autoPreamp, "Tự động đặt tiền khuếch đại để giảm nguy cơ clip");
        AutomationProperties.SetLiveSetting(_responseSummary, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_clipWarning, AutomationLiveSetting.Polite);
        _preamp.TextChanged += (_, _) =>
        {
            if (_autoPreamp.IsChecked != true)
            {
                QueueResponse();
            }
        };
        _autoPreamp.Checked += (_, _) => SetAutoPreamp(true);
        _autoPreamp.Unchecked += (_, _) => SetAutoPreamp(false);
        _graph.BandSelected += index => _bandSelector.SelectedIndex = index;
        _graph.BandAdjusted += (index, band) =>
        {
            BandFields fields = _bands[index];
            fields.Frequency.Text = band.FrequencyHz.ToString(CultureInfo.CurrentCulture);
            fields.Gain.Text = band.GainDb.ToString(CultureInfo.CurrentCulture);
            fields.Q.Text = band.Q.ToString(CultureInfo.CurrentCulture);
        };
        _graph.BandDragged += (index, frequency, gain) =>
        {
            BandFields fields = _bands[index];
            fields.Frequency.Text = frequency.ToString(CultureInfo.CurrentCulture);
            fields.Gain.Text = gain.ToString(CultureInfo.CurrentCulture);
        };
    }

    private void SetAutoPreamp(bool enabled)
    {
        if (_loadingFields)
        {
            return;
        }
        if (enabled)
        {
            _manualPreamp = _preamp.Text;
        }
        else
        {
            _preamp.Text = _manualPreamp;
        }
        _preamp.IsEnabled = !enabled;
        RefreshResponse();
    }

    private void QueueResponse()
    {
        if (!_loadingFields && !_responseTimer.IsRunning)
        {
            _responseTimer.Start();
        }
    }

    public void RefreshTrackFormat() => QueueResponse();

    private EqFrequencyResponse MeasureFilters(IReadOnlyList<EqBand> bands)
    {
        int sampleRate = _sampleRate() ?? ReferenceSampleRate;
        if (_response is null || _measuredSampleRate != sampleRate || !_measuredBands.SequenceEqual(bands))
        {
            _response = new ParametricEqualizer(0, bands).MeasureResponse(sampleRate);
            _measuredSampleRate = sampleRate;
            _measuredBands = bands;
        }
        return _response;
    }

    private void RefreshResponse()
    {
        if (ReadFields(reportError: false) is not { } draft)
        {
            _graph.ShowResponse(null, [], 0, -1);
            _responseSummary.Text = "Hoàn tất các giá trị đang nhập để xem đáp tuyến.";
            _clipWarning.Text = "";
            return;
        }

        EqFrequencyResponse response = MeasureFilters(draft.Bands);
        if (_autoPreamp.IsChecked == true)
        {
            _preamp.Text = draft.PreampDb.ToString(CultureInfo.CurrentCulture);
        }
        _graph.ShowResponse(response, draft.Bands, draft.PreampDb, _bandSelector.SelectedIndex);

        double peak = response.PeakDb + draft.PreampDb;
        string label = $"Đáp tuyến EQ · {_measuredSampleRate / 1000d:0.##} kHz";
        if (_sampleRate() is null)
        {
            label += " tham chiếu";
        }
        int skipped = draft.Bands.Count(band => band.FrequencyHz >= response.NyquistHz);
        if (skipped > 0)
        {
            label += $" · {skipped} dải ngoài giới hạn tần số";
        }
        label += "\nKéo điểm hoặc chọn dải để chỉnh.";
        if (_responseSummary.Text != label)
        {
            _responseSummary.Text = label;
        }
        string warning = peak > 0.05 ? $"Có thể clip · đỉnh khoảng +{peak:0.0} dB." : "";
        if (_clipWarning.Text != warning) _clipWarning.Text = warning;
    }
}
