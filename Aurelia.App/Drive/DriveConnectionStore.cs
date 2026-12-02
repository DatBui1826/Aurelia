using System.Security.Cryptography;
using System.Text.Json;

namespace Aurelia.App.Drive;

internal sealed record DriveConnection(string ClientId, string AccountId, string RefreshToken);

internal sealed class DriveConnectionStore(string path)
{
    public DriveConnection? Read()
    {
        try
        {
            byte[] protectedBytes = File.ReadAllBytes(path);
            byte[] bytes = ProtectedData.Unprotect(protectedBytes, null, DataProtectionScope.CurrentUser);
            try
            {
                return JsonSerializer.Deserialize<DriveConnection>(bytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException)
        {
            throw new DriveException("Không đọc được kết nối đã lưu. Hãy kết nối lại với Google Drive.");
        }
    }

    public void Save(DriveConnection connection)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(connection);
        string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temporaryPath, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser));
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public void Clear()
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }
}
