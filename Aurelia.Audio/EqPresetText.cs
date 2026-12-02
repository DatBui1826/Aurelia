using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Aurelia.Audio;

public static partial class EqPresetText
{
    private const int MaxFileBytes = 64 * 1024;
    private const string Number = @"[-+]?(?:[0-9]+(?:[.,][0-9]*)?|[.,][0-9]+)(?:[eE][-+]?[0-9]+)?";
    private const string Frequency = @"[-+]?(?:[0-9]+(?:\u00a0[0-9]{3})*(?:[.,][0-9]*)?|[.,][0-9]+)(?:[eE][-+]?[0-9]+)?";
    private const RegexOptions Syntax = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    [GeneratedRegex(@"^Preamp\s*:\s*(?<gain>" + Number + @")\s*dB$", Syntax)]
    private static partial Regex PreampLine();

    [GeneratedRegex(@"^Filter(?:\s+[0-9]+)?\s*:\s*ON\s+(?<type>PK|PEQ|LSC|HSC)\s+Fc\s*(?<frequency>" + Frequency +
        @")\s*Hz\s+Gain\s*(?<gain>" + Number + @")\s*dB\s+Q\s*(?<q>" + Number + @")$", Syntax)]
    private static partial Regex FilterLine();

    [GeneratedRegex(@"^Filter(?:\s+[0-9]+)?\s*:\s*OFF(?:\s.*)?$", Syntax)]
    private static partial Regex DisabledLine();

    public static ParametricEqualizer ReadFile(string path) => Parse(ReadFileText(path));

    public static string ReadFileText(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > MaxFileBytes)
        {
            throw new InvalidDataException("File preset vượt quá 64 KiB.");
        }

        using var reader = new StreamReader(file, new UTF8Encoding(false, true));
        return reader.ReadToEnd();
    }

    public static ParametricEqualizer Parse(string text)
    {
        if (text.Length > MaxFileBytes)
        {
            throw new InvalidDataException("Nội dung preset vượt quá 64 KiB.");
        }

        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        var bands = new List<EqBand>();
        double preamp = 0;
        int lineNumber = 0;
        int lastPreampLine = 0;
        bool hasSettings = false;
        while (reader.ReadLine() is { } raw)
        {
            lineNumber++;
            int comment = raw.IndexOf('#');
            string line = (comment < 0 ? raw : raw[..comment]).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            hasSettings = true;
            if (PreampLine().Match(line) is { Success: true } preampMatch)
            {
                preamp += ReadNumber(preampMatch, "gain");
                lastPreampLine = lineNumber;
                continue;
            }

            if (DisabledLine().IsMatch(line))
            {
                continue;
            }

            Match filter = FilterLine().Match(line);
            if (!filter.Success)
            {
                throw InvalidLine(lineNumber, "chỉ hỗ trợ Preamp và Filter PK, LSC hoặc HSC có Q.");
            }

            if (bands.Count >= ParametricEqualizer.MaxBands)
            {
                throw InvalidLine(lineNumber, $"preset chỉ hỗ trợ tối đa {ParametricEqualizer.MaxBands} dải đang bật.");
            }

            EqFilterType type = filter.Groups["type"].Value.ToUpperInvariant() switch
            {
                "LSC" => EqFilterType.LowShelf,
                "HSC" => EqFilterType.HighShelf,
                _ => EqFilterType.Peaking
            };
            var band = new EqBand((float)ReadNumber(filter, "frequency"), (float)ReadNumber(filter, "gain"),
                (float)ReadNumber(filter, "q"), type);
            try
            {
                ParametricEqualizer.ValidateBand(band);
            }
            catch (ArgumentOutOfRangeException exception)
            {
                string parameter = exception.ParamName switch
                {
                    nameof(EqBand.FrequencyHz) => "tần số phải từ 20 đến 20000 Hz.",
                    nameof(EqBand.GainDb) => $"mức chỉnh phải từ {ParametricEqualizer.MinGainDb} đến +{ParametricEqualizer.MaxGainDb} dB.",
                    _ => "Q phải từ 0,1 đến 10."
                };
                throw InvalidLine(lineNumber, parameter);
            }

            bands.Add(band);
        }

        if (!hasSettings)
        {
            throw new InvalidDataException("File preset không có dòng Preamp hoặc Filter.");
        }

        float preampDb = (float)preamp;
        if (!float.IsFinite(preampDb) || preampDb is < ParametricEqualizer.MinPreampDb or > ParametricEqualizer.MaxPreampDb)
        {
            throw InvalidLine(lastPreampLine, "tổng tiền khuếch đại phải từ -24 đến 0 dB.");
        }

        return new ParametricEqualizer(preampDb, bands);
    }

    public static string Format(ParametricEqualizer preset)
    {
        var text = new StringBuilder().Append("Preamp: ").Append(NumberText(preset.PreampDb)).AppendLine(" dB");
        for (int index = 0; index < preset.Bands.Count; index++)
        {
            EqBand band = preset.Bands[index];
            string type = band.Type switch
            {
                EqFilterType.LowShelf => "LSC",
                EqFilterType.HighShelf => "HSC",
                _ => "PK"
            };
            string frequency = NumberText(band.FrequencyHz);
            if (HasThreeFractionalDigits(frequency))
            {
                // Equalizer APO interprets this shape as thousands notation.
                frequency += "0";
            }

            text.AppendLine(CultureInfo.InvariantCulture,
                $"Filter {index + 1}: ON {type} Fc {frequency} Hz Gain {NumberText(band.GainDb)} dB Q {NumberText(band.Q)}");
        }

        return text.ToString();
    }

    private static double ReadNumber(Match match, string group)
    {
        string number = match.Groups[group].Value.Replace(',', '.').Replace("\u00a0", "");
        if (group == "frequency" && HasThreeFractionalDigits(number))
        {
            number = number.Remove(number.Length - 4, 1);
        }

        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : double.NaN;
    }

    private static bool HasThreeFractionalDigits(string number)
        => number.Length >= 5 && number[^4] == '.' && !number.Contains('e', StringComparison.OrdinalIgnoreCase);

    private static string NumberText(float value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static InvalidDataException InvalidLine(int line, string reason) => new($"Dòng {line} — {reason}");
}
