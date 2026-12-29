using System.Text.Json;

namespace Aurelia.App;

internal sealed record SessionState(
    string Theme = "Default",
    bool Shuffle = false,
    bool Repeat = false,
    bool ShowRemainingTime = false,
    string? LastLocalPath = null,
    double PositionSeconds = 0,
    string? PreferredDeviceId = null,
    int ReplayGainMode = 0,
    bool PreferExclusive = false,
    bool SidebarCollapsed = false,
    bool HideRightQueue = false,
    bool MinimizeToTrayOnClose = true);

internal static class SessionStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static SessionState Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return new SessionState();
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<SessionState>(json, JsonOptions) ?? new SessionState();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new SessionState();
        }
    }

    public static void Save(string path, SessionState state)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temp = path + $".{Guid.NewGuid():N}.part";
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(state, JsonOptions));
                File.Move(temp, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine(error);
        }
    }
}
