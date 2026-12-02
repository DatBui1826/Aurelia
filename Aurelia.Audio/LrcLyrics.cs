using System.Globalization;
using System.Text.RegularExpressions;

namespace Aurelia.Audio;

public sealed record LrcLine(TimeSpan Time, string Text);

public sealed partial class LrcLyrics
{
    private LrcLyrics(LrcLine[] lines, int offsetMilliseconds)
    {
        Lines = Array.AsReadOnly(lines);
        OffsetMilliseconds = offsetMilliseconds;
    }

    public IReadOnlyList<LrcLine> Lines { get; }
    public int OffsetMilliseconds { get; }

    public static LrcLyrics Parse(string text)
    {
        int fileOffset = 0;
        var cues = new List<LrcLine>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } raw)
        {
            string line = raw.Trim().TrimStart('\uFEFF');
            if (line.StartsWith("[offset:", StringComparison.OrdinalIgnoreCase) && line.EndsWith(']') &&
                int.TryParse(line.AsSpan(8, line.Length - 9), NumberStyles.Integer, CultureInfo.InvariantCulture, out int offset))
            {
                fileOffset = offset;
                continue;
            }

            int start = 0;
            var times = new List<TimeSpan>();
            for (var match = TimestampTag().Match(line); match.Success; match = match.NextMatch())
            {
                if (!int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes))
                {
                    break;
                }

                int seconds = int.Parse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
                var fraction = match.Groups[3].ValueSpan;
                int milliseconds = fraction.IsEmpty ? 0 : int.Parse(fraction, CultureInfo.InvariantCulture);
                milliseconds *= fraction.Length switch { 1 => 100, 2 => 10, _ => 1 };
                times.Add(TimeSpan.FromMilliseconds(minutes * 60_000L + seconds * 1_000L + milliseconds));
                start = match.Index + match.Length;
            }

            if (times.Count > 0)
            {
                string words = line[start..].Trim();
                cues.AddRange(times.Select(time => new LrcLine(time, words)));
            }
        }

        var lines = cues.GroupBy(cue => cue.Time).OrderBy(group => group.Key)
            .Select(group => new LrcLine(group.Key, string.Join('\n', group.Select(cue => cue.Text)
                .Where(words => words.Length > 0).Distinct(StringComparer.Ordinal))))
            .ToArray();
        return new LrcLyrics(lines, fileOffset);
    }

    public int FindActiveLine(TimeSpan playbackPosition, int correctionMilliseconds = 0)
    {
        decimal position = (decimal)playbackPosition.Ticks + OffsetTicks(correctionMilliseconds);
        int start = 0;
        int end = Lines.Count;
        while (start < end)
        {
            int middle = start + (end - start) / 2;
            if (Lines[middle].Time.Ticks <= position)
            {
                start = middle + 1;
            }
            else
            {
                end = middle;
            }
        }

        int active = start - 1;
        return active >= 0 && Lines[active].Text.Length > 0 ? active : -1;
    }

    public TimeSpan GetSeekPosition(LrcLine line, int correctionMilliseconds = 0)
        => TimeSpan.FromTicks((long)Math.Clamp((decimal)line.Time.Ticks - OffsetTicks(correctionMilliseconds), 0, long.MaxValue));

    private long OffsetTicks(int correctionMilliseconds)
        => ((long)OffsetMilliseconds + correctionMilliseconds) * TimeSpan.TicksPerMillisecond;

    [GeneratedRegex(@"\G\[([0-9]+):([0-5][0-9])(?:[.:]([0-9]{1,3}))?\]", RegexOptions.CultureInvariant)]
    private static partial Regex TimestampTag();
}
