using System.Text.Json;
using Aurelia.Audio;

namespace Aurelia.App;

internal sealed record HeadphonePreset(string Model, string Measurement, Uri Source, ParametricEqualizer Settings)
{
    public string Label => $"{Model} · {Measurement}";
}

internal static class AutoEqCatalog
{
    private const string SourcePrefix = "# AutoEq source: ";
    private static readonly Lazy<HeadphonePreset[]> Profiles = new(Load);
    private static readonly Lazy<string> LicenseComments = new(ReadLicenseComments);

    public static IReadOnlyList<HeadphonePreset> Search(string query)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(SearchKey).Where(term => term.Length > 0).ToArray();
        return Profiles.Value.Where(preset =>
        {
            string key = SearchKey(preset.Label);
            return terms.All(term => key.Contains(term, StringComparison.Ordinal));
        }).ToArray();
    }

    public static HeadphonePreset? ReadSource(string text)
    {
        using var reader = new StringReader(text);
        string? first = reader.ReadLine()?.TrimStart('\uFEFF');
        return first is not null && first.StartsWith(SourcePrefix, StringComparison.Ordinal)
            ? Profiles.Value.FirstOrDefault(preset => preset.Source.AbsoluteUri == first[SourcePrefix.Length..])
            : null;
    }

    public static string Format(ParametricEqualizer settings, HeadphonePreset? source)
    {
        string config = EqPresetText.Format(settings);
        if (source is null)
        {
            return config;
        }

        return $"{SourcePrefix}{source.Source.AbsoluteUri}{Environment.NewLine}" +
            $"# Based on AutoEq for {source.Model}. Measurements: {source.Measurement}.{Environment.NewLine}" +
            LicenseComments.Value + config;
    }

    private static HeadphonePreset[] Load()
    {
        using var data = OpenResource("Aurelia.AutoEqCatalog.json");
        var rows = JsonSerializer.Deserialize<CatalogRow[]>(data) ?? throw new InvalidDataException("Thiếu danh mục AutoEq.");
        return rows.Select(row => new HeadphonePreset(row.Model, row.Measurement, row.Source,
            EqPresetText.Parse(string.Join('\n', row.Lines)))).ToArray();
    }

    private static string ReadLicenseComments()
    {
        using var reader = new StreamReader(OpenResource("Aurelia.AutoEq-LICENSE.txt"));
        return string.Join(Environment.NewLine, reader.ReadToEnd().TrimEnd().Split('\n')
            .Select(line => "# " + line.TrimEnd('\r'))) + Environment.NewLine;
    }

    private static Stream OpenResource(string name) => typeof(AutoEqCatalog).Assembly.GetManifestResourceStream(name)
        ?? throw new InvalidDataException($"Thiếu tài nguyên {name}.");

    private static string SearchKey(string text) => new(text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private sealed record CatalogRow(string Model, string Measurement, Uri Source, string[] Lines);
}
