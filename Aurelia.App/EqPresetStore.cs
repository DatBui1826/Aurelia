using System.Text;
using Aurelia.Audio;
using Microsoft.Data.Sqlite;

namespace Aurelia.App;

internal sealed record EqPreset(string Name, string Text);

internal sealed class EqPresetStore(string databasePath)
{
    public IReadOnlyList<EqPreset> ReadAll()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name, config FROM eq_presets ORDER BY name_key";
        using var reader = command.ExecuteReader();
        var presets = new List<EqPreset>();
        while (reader.Read())
        {
            presets.Add(new EqPreset(reader.GetString(0), reader.GetString(1)));
        }

        return presets;
    }

    public bool Save(string name, ParametricEqualizer settings, bool update = false, HeadphonePreset? source = null)
    {
        string normalizedName = NormalizeName(name);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = update
            ? "UPDATE eq_presets SET config = $config WHERE name_key = $key"
            : "INSERT INTO eq_presets (name_key, name, config) VALUES ($key, $name, $config) ON CONFLICT (name_key) DO NOTHING";
        command.Parameters.AddWithValue("$key", NameKey(normalizedName));
        if (!update)
        {
            command.Parameters.AddWithValue("$name", normalizedName);
        }
        command.Parameters.AddWithValue("$config", AutoEqCatalog.Format(settings, source));
        return command.ExecuteNonQuery() != 0;
    }

    public static string NormalizeName(string name)
    {
        name = name.Trim().Normalize(NormalizationForm.FormC);
        if (name.Length is < 1 or > 80 || name.Any(char.IsControl))
        {
            throw new ArgumentException("Tên preset cần từ 1 đến 80 ký tự và nằm trên một dòng.", nameof(name));
        }

        return name;
    }

    public static string NameKey(string name) => name.Trim().Normalize(NormalizationForm.FormC).ToUpperInvariant();

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(databasePath)!);
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Pooling = false,
            DefaultTimeout = 5
        }.ToString());
        try
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS eq_presets (
                    name_key TEXT NOT NULL PRIMARY KEY, name TEXT NOT NULL, config TEXT NOT NULL
                )
                """;
            command.ExecuteNonQuery();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
