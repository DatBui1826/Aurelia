namespace Aurelia.App.Drive;

internal static class DriveItemId
{
    public static bool IsValid(string? id) => id is { Length: > 0 } &&
        id.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    public static Uri? GetFolderBrowserUri(string? id) => IsValid(id) &&
        Uri.TryCreate($"https://drive.google.com/drive/folders/{id}", UriKind.Absolute, out var uri) ? uri : null;
}
