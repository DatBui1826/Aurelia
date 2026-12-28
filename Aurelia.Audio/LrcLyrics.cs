using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Aurelia.Audio;

public enum LrcWordState { Upcoming, Current, Sung }

public readonly record struct LrcWord(int Index, int Length, TimeSpan Start, TimeSpan? End)
{
    public LrcWordState StateAt(TimeSpan position) => position < Start ? LrcWordState.Upcoming :
        position >= End ? LrcWordState.Sung : LrcWordState.Current;
}

public sealed record LrcLine(TimeSpan Time, string Text)
{
    public IReadOnlyList<LrcWord> Words { get; init; } = Array.Empty<LrcWord>();
}

public sealed partial class LrcLyrics
{
    private const string Timestamp = @"([0-9]+):([0-5][0-9])(?:[.:]([0-9]{1,3}))?";

    private LrcLyrics(LrcLine[] lines, int offsetMilliseconds)
    {
        Lines = Array.AsReadOnly(lines);
        OffsetMilliseconds = offsetMilliseconds;
        HasWordTiming = lines.Any(line => line.Words.Count > 0);
    }

    public IReadOnlyList<LrcLine> Lines { get; }
    public int OffsetMilliseconds { get; }
    public bool HasWordTiming { get; }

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
                if (!TryReadTimestamp(match, out var time))
                {
                    break;
                }

                times.Add(time);
                start = match.Index + match.Length;
            }

            string words = VoicePrefix().Replace(line[start..].Trim(), "");
            if (times.Count == 0)
            {
                var firstWordTag = WordTimestampTag().Match(words);
                if (firstWordTag.Index != 0 || !TryReadTimestamp(firstWordTag, out var firstWordTime))
                {
                    continue;
                }

                times.Add(firstWordTime);
            }

            string untrimmed = WordTimestampTag().Replace(words, "");
            string display = untrimmed.Trim();
            var timedWords = ReadWords(words, times[0], untrimmed.Length - untrimmed.TrimStart().Length, display.Length);
            foreach (var time in times)
            {
                var shifted = timedWords;
                if (timedWords.Count > 0 && time != times[0])
                {
                    TimeSpan shift = time - times[0];
                    shifted = timedWords.Select(word => word with { Start = word.Start + shift, End = word.End + shift }).ToArray();
                }
                cues.Add(new LrcLine(time, display) { Words = shifted });
            }
        }

        var lines = cues.GroupBy(cue => cue.Time).OrderBy(group => group.Key)
            .Select(MergeLines)
            .ToArray();
        return new LrcLyrics(lines, fileOffset);
    }

    public int FindActiveLine(TimeSpan playbackPosition, int correctionMilliseconds = 0)
    {
        long position = GetTimingPosition(playbackPosition, correctionMilliseconds).Ticks;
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

    public TimeSpan GetTimingPosition(TimeSpan position, int correctionMilliseconds = 0)
        => TimeSpan.FromTicks((long)Math.Clamp((decimal)position.Ticks + OffsetTicks(correctionMilliseconds), long.MinValue, long.MaxValue));

    public LrcLyrics WithUniversalWordTiming(TimeSpan? trackDuration = null)
    {
        if (Lines.Count == 0) return this;
        var enhanced = new LrcLine[Lines.Count];
        for (int i = 0; i < Lines.Count; i++)
        {
            var line = Lines[i];
            if (line.Words.Count > 0 || string.IsNullOrWhiteSpace(line.Text))
            {
                enhanced[i] = line;
                continue;
            }

            TimeSpan? nextTime = null;
            for (int j = i + 1; j < Lines.Count; j++)
            {
                if (Lines[j].Time > line.Time)
                {
                    nextTime = Lines[j].Time;
                    break;
                }
            }
            if (nextTime is null && trackDuration is { } total && total > line.Time)
            {
                nextTime = total;
            }
            enhanced[i] = BuildEstimatedWordLine(line, nextTime);
        }
        return new LrcLyrics(enhanced, OffsetMilliseconds);
    }

    public static LrcLyrics? FromPlainText(string? plainText, TimeSpan trackDuration)
    {
        if (string.IsNullOrWhiteSpace(plainText)) return null;
        double totalSeconds = trackDuration > TimeSpan.Zero ? trackDuration.TotalSeconds : 180.0;

        string[] rawLines = plainText.ReplaceLineEndings("\n").Split('\n');
        var entries = new List<(string? Text, double Weight)>();
        bool previousWasBlank = true;
        foreach (string raw in rawLines)
        {
            string trimmed = raw.Trim();
            if (trimmed.Length == 0)
            {
                if (!previousWasBlank && entries.Count > 0)
                {
                    entries.Add((null, 1.4)); // Stanza breathing pause
                }
                previousWasBlank = true;
                continue;
            }
            previousWasBlank = false;
            int nonSpace = 0;
            foreach (char c in trimmed)
            {
                if (!char.IsWhiteSpace(c)) nonSpace++;
            }
            double weight = Math.Clamp(0.65 + nonSpace * 0.06, 0.85, 4.5);
            entries.Add((trimmed, weight));
        }

        while (entries.Count > 0 && entries[^1].Text is null)
        {
            entries.RemoveAt(entries.Count - 1);
        }
        if (entries.Count == 0) return null;

        double intro = Math.Clamp(totalSeconds * 0.065, Math.Min(2.0, totalSeconds * 0.1), 14.0);
        double outro = Math.Clamp(totalSeconds * 0.055, Math.Min(1.5, totalSeconds * 0.08), 12.0);
        double activeSpan = Math.Max(totalSeconds * 0.5, totalSeconds - intro - outro);
        double totalWeight = entries.Sum(e => e.Weight);

        var lines = new List<LrcLine>(entries.Count);
        double cursor = intro;
        foreach (var entry in entries)
        {
            double slice = activeSpan * entry.Weight / totalWeight;
            if (entry.Text is not null)
            {
                lines.Add(new LrcLine(TimeSpan.FromSeconds(cursor), entry.Text));
            }
            cursor += slice;
        }

        return new LrcLyrics(lines.ToArray(), 0).WithUniversalWordTiming(TimeSpan.FromSeconds(totalSeconds));
    }

    public static LrcLine BuildEstimatedWordLine(LrcLine line, TimeSpan? nextTime)
    {
        if (line.Words.Count > 0 || string.IsNullOrWhiteSpace(line.Text))
        {
            return line;
        }

        string text = line.Text;
        var spans = TokenizeKaraokeSpans(text);
        if (spans.Count == 0) return line;

        int totalChars = spans.Sum(s => Math.Max(1, s.Length));
        double naturalSeconds = Math.Clamp(spans.Count * 0.28 + totalChars * 0.045, 0.85, 6.2);
        double durationSeconds;
        if (nextTime is { } next && next > line.Time)
        {
            double gapSeconds = (next - line.Time).TotalSeconds;
            double maxInGap = Math.Max(0.45, gapSeconds * 0.92);
            // Short phrases before long instrumental gaps finish naturally; tight lines fit cleanly inside the gap.
            durationSeconds = gapSeconds <= naturalSeconds * 1.45
                ? maxInGap
                : Math.Min(maxInGap, naturalSeconds * 1.15);
        }
        else
        {
            durationSeconds = naturalSeconds;
        }

        var words = new LrcWord[spans.Count];
        double totalWeight = spans.Sum(s => 0.45 + Math.Max(1, s.Length) * 0.22);
        double cursor = 0;
        for (int w = 0; w < spans.Count; w++)
        {
            double weight = 0.45 + Math.Max(1, spans[w].Length) * 0.22;
            double slice = durationSeconds * weight / totalWeight;
            TimeSpan start = line.Time + TimeSpan.FromSeconds(cursor);
            TimeSpan end = line.Time + TimeSpan.FromSeconds(cursor + slice);
            words[w] = new LrcWord(spans[w].Index, spans[w].Length, start, end);
            cursor += slice;
        }
        return line with { Words = words };
    }

    private static List<(int Index, int Length)> TokenizeKaraokeSpans(string text)
    {
        var spans = new List<(int Index, int Length)>();
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) break;

            if (IsCjkSyllableChar(text[i]))
            {
                int start = i;
                i++;
                // Keep small kana / prolonged sound mark / attached punctuation with the preceding CJK syllable
                while (i < text.Length && IsCjkContinuation(text[i])) i++;
                spans.Add((start, i - start));
                continue;
            }

            int wordStart = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && !IsCjkSyllableChar(text[i])) i++;
            if (i > wordStart) spans.Add((wordStart, i - wordStart));
        }
        return spans;
    }

    private static bool IsCjkSyllableChar(char c) =>
        (c >= '\u3040' && c <= '\u30FF') || // Hiragana & Katakana
        (c >= '\u4E00' && c <= '\u9FFF') || // CJK Unified Ideographs
        (c >= '\u3400' && c <= '\u4DBF');   // CJK Extension A

    private static bool IsCjkContinuation(char c) =>
        c is 'ー' or 'っ' or 'ッ' or 'ゃ' or 'ゅ' or 'ょ' or 'ャ' or 'ュ' or 'ョ'
            or 'ぁ' or 'ぃ' or 'ぅ' or 'ぇ' or 'ぉ' or 'ァ' or 'ィ' or 'ゥ' or 'ェ' or 'ォ'
            or '、' or '。' or '！' or '？' or '」' or '』' or '）' or ',' or '.' or '!' or '?';

    private long OffsetTicks(int correctionMilliseconds)
        => ((long)OffsetMilliseconds + correctionMilliseconds) * TimeSpan.TicksPerMillisecond;

    private static IReadOnlyList<LrcWord> ReadWords(string source, TimeSpan lineTime, int trimmedStart, int displayLength)
    {
        if (!source.StartsWith('<'))
        {
            return Array.Empty<LrcWord>();
        }

        var tags = WordTimestampTag().Matches(source);
        var times = new TimeSpan[tags.Count];
        var previous = lineTime;
        for (int i = 0; i < tags.Count; i++)
        {
            if ((i == 0 && tags[i].Index != 0) || !TryReadTimestamp(tags[i], out times[i]) || times[i] < previous)
            {
                return Array.Empty<LrcWord>();
            }
            previous = times[i];
        }

        var words = new List<LrcWord>();
        int textOffset = -trimmedStart;
        for (int i = 0; i < tags.Count; i++)
        {
            int start = tags[i].Index + tags[i].Length;
            int next = i + 1;
            int end = next < tags.Count ? tags[next].Index : source.Length;
            int wordStart = Math.Max(0, textOffset);
            textOffset += end - start;
            int wordEnd = Math.Min(displayLength, textOffset);
            if (wordEnd > wordStart && !source.AsSpan(start, end - start).IsWhiteSpace())
            {
                words.Add(new LrcWord(wordStart, wordEnd - wordStart, times[i], next < tags.Count ? times[next] : null));
            }
        }
        return words.Count == 0 ? Array.Empty<LrcWord>() : words.AsReadOnly();
    }

    private static LrcLine MergeLines(IGrouping<TimeSpan, LrcLine> group)
    {
        var text = new StringBuilder();
        var words = new List<LrcWord>();
        foreach (var matching in group.Where(line => line.Text.Length > 0).GroupBy(line => line.Text, StringComparer.Ordinal))
        {
            var line = matching.FirstOrDefault(line => line.Words.Count > 0) ?? matching.First();
            if (text.Length > 0) text.Append('\n');
            int offset = text.Length;
            words.AddRange(line.Words.Select(word => word with { Index = word.Index + offset }));
            text.Append(line.Text);
        }
        return new LrcLine(group.Key, text.ToString()) { Words = words.Count == 0 ? Array.Empty<LrcWord>() : words.AsReadOnly() };
    }

    private static bool TryReadTimestamp(Match match, out TimeSpan time)
    {
        time = default;
        if (!match.Success || !int.TryParse(match.Groups[1].ValueSpan, NumberStyles.None,
                CultureInfo.InvariantCulture, out int minutes))
        {
            return false;
        }

        int seconds = int.Parse(match.Groups[2].ValueSpan, CultureInfo.InvariantCulture);
        var fraction = match.Groups[3].ValueSpan;
        int milliseconds = fraction.IsEmpty ? 0 : int.Parse(fraction, CultureInfo.InvariantCulture);
        milliseconds *= fraction.Length switch { 1 => 100, 2 => 10, _ => 1 };
        time = TimeSpan.FromMilliseconds(minutes * 60_000L + seconds * 1_000L + milliseconds);
        return true;
    }

    [GeneratedRegex(@"\G\[" + Timestamp + @"\]", RegexOptions.CultureInvariant)]
    private static partial Regex TimestampTag();

    [GeneratedRegex("<" + Timestamp + ">", RegexOptions.CultureInvariant)]
    private static partial Regex WordTimestampTag();

    [GeneratedRegex(@"^v[0-9]+:[ \t]*(?=<" + Timestamp + ">)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex VoicePrefix();
}
