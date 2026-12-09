using Aurelia.Audio;

namespace Aurelia.App;

internal enum AudioSignalStatus
{
    NoTrack,
    NoOutput,
    Suspended,
    Shared,
    Resampled,
    Exclusive,
    Dsp,
    MatchingPcm
}

internal sealed record AudioSignalStep(string Title, string Detail);

internal sealed record AudioSignalPath(AudioSignalStatus Status, string Title, string Detail, string OutputLabel,
    bool HiRes, IReadOnlyList<AudioSignalStep> Steps, string? Fallback = null)
{
    public string ChipLabel => Status switch
    {
        AudioSignalStatus.MatchingPcm => "Bit-perfect",
        AudioSignalStatus.Dsp => "DSP",
        AudioSignalStatus.Shared => "Shared · giữ tần số",
        AudioSignalStatus.Resampled => "Shared · đổi tần số",
        _ => OutputLabel
    };

    public static AudioSignalPath Describe(TrackDetails? track, bool hasSession, bool suspended)
    {
        if (track is null)
        {
            return new(AudioSignalStatus.NoTrack, "Chưa có bài đang mở",
                "Mở một bài để xem định dạng từ file nguồn đến thiết bị phát.", "Tín hiệu", false, []);
        }

        bool hiRes = TrackFormat.IsHighResolution(track.Source.BitsPerSample, track.Source.SampleRate);
        var steps = new List<AudioSignalStep>
        {
            new("File nguồn", Format(track.Source)),
            new("PCM giải mã", Format(track.Decoded))
        };
        if (!hasSession || suspended)
        {
            return suspended
                ? new(AudioSignalStatus.Suspended, "Đầu ra tạm ngưng",
                    "Bấm Phát để mở lại đường tín hiệu tới thiết bị mặc định của Windows.", "Tạm ngưng", hiRes, steps)
                : new(AudioSignalStatus.NoOutput, "Chưa mở đầu ra",
                    "Định dạng của luồng phát sẽ xuất hiện khi WASAPI mở thiết bị.", "Tín hiệu", hiRes, steps);
        }

        string? preamp = track.EqualizerPreampDb is { } gain ? $" · Preamp {gain:0.##} dB" : null;
        steps.Add(new("EQ tham số (PEQ)", track.IsEqualized
            ? $"Đã bật cho luồng này{preamp} · {Format(track.WasapiInput)}"
            : "Đang bỏ qua"));

        bool shared = track.OutputMode == PlaybackMode.Shared;
        string outputLabel = shared ? "WASAPI Shared" : "WASAPI Exclusive";
        if (track.WasapiInput != track.Output)
        {
            steps.Add(new("Thích ứng định dạng", $"{Format(track.WasapiInput)} → {Format(track.Output)}"));
        }
        steps.Add(new(outputLabel, Format(track.Output)));

        bool resampled = shared && track.Output.SampleRate != track.Mix.SampleRate;
        string rateChange = $"{Rate(track.Output.SampleRate)} → {Rate(track.Mix.SampleRate)}";
        if (shared)
        {
            steps.Add(new("Bộ trộn Windows", resampled
                ? $"Đổi tần số lấy mẫu {rateChange} · {Format(track.Mix)}"
                : Format(track.Mix)));
        }
        steps.Add(new("Thiết bị phát", track.OutputDeviceName ?? "Thiết bị mặc định của Windows"));

        if (shared)
        {
            string? fallback = track.Fallback switch
            {
                { Reason: ExclusiveFallbackReason.UnsupportedFormat } =>
                    "Aurelia dùng Shared vì thiết bị không hỗ trợ định dạng Exclusive phù hợp.",
                { Reason: ExclusiveFallbackReason.EndpointUnavailable, ErrorCode: { } code } =>
                    $"Aurelia dùng Shared vì Windows từ chối mở Exclusive (0x{code:X8}).",
                { Reason: ExclusiveFallbackReason.EndpointUnavailable } =>
                    "Aurelia dùng Shared vì Windows không mở được Exclusive.",
                _ => null
            };
            bool rateChanged = track.Source.SampleRate != track.Output.SampleRate || resampled;
            return new(rateChanged ? AudioSignalStatus.Resampled : AudioSignalStatus.Shared,
                rateChanged ? "Shared · đổi tần số" : "Shared · giữ tần số",
                resampled ? $"Windows đổi tần số lấy mẫu {rateChange}." : rateChanged
                    ? $"Luồng được đổi từ {Rate(track.Source.SampleRate)} sang {Rate(track.Output.SampleRate)} trước bộ trộn Windows."
                    : $"Bộ trộn Windows giữ tần số lấy mẫu {Rate(track.Mix.SampleRate)}.",
                outputLabel, hiRes, steps, fallback);
        }
        if (track.IsEqualized)
        {
            return new(AudioSignalStatus.Dsp, "Luồng có xử lý DSP",
                "PEQ được áp dụng trước khi WASAPI Exclusive gửi luồng đến thiết bị.", outputLabel, hiRes, steps);
        }
        bool matchingPcm = track.Decoded.Encoding == "Pcm" &&
            track.Source.SampleRate == track.Decoded.SampleRate &&
            track.Source.BitsPerSample == track.Decoded.BitsPerSample &&
            track.Source.Channels == track.Decoded.Channels &&
            track.Decoded == track.WasapiInput && track.WasapiInput == track.Output;
        return matchingPcm
            ? new(AudioSignalStatus.MatchingPcm, "Bit-perfect",
                "WASAPI Exclusive giữ nguyên tần số lấy mẫu, số kênh và số bit hữu dụng của nguồn.",
                outputLabel, hiRes, steps)
            : new(AudioSignalStatus.Exclusive, "WASAPI Exclusive",
                "Thiết bị nhận luồng Exclusive. Các định dạng thực tế được hiển thị theo từng bước.",
                outputLabel, hiRes, steps);
    }

    public static string Format(TrackFormat format)
    {
        string encoding = format.Encoding switch
        {
            "Pcm" => "PCM",
            "IeeeFloat" => "PCM float",
            _ => format.Encoding
        };
        string bits = format.BitsPerSample == format.ContainerBits ? $"{format.BitsPerSample} bit" :
            $"{format.BitsPerSample} bit trong mẫu {format.ContainerBits} bit";
        return $"{encoding} · {bits} / {Rate(format.SampleRate)} · {format.Channels} kênh";
    }

    private static string Rate(int hz) => $"{hz / 1000d:0.###} kHz";
}
