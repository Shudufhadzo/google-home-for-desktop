using DesktopShared;
using System.Text.Json;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.DataProtection;

namespace HomeManager.WindowsApp.Services;

// Encrypt endpoint and token together, so editing preferences cannot redirect the token.
internal record HubCredentials(string Address, string Token)
{
    const string FileName = "connection.json";
    public static async Task<HubCredentials?> LoadAsync()
    {
        var encrypted = LocalStore.Load<string?>(FileName, null);
        if (encrypted == null) return null;
        var data = await new DataProtectionProvider().UnprotectAsync(CryptographicBuffer.DecodeFromBase64String(encrypted));
        return JsonSerializer.Deserialize<HubCredentials>(CryptographicBuffer.ConvertBinaryToString(BinaryStringEncoding.Utf8, data));
    }

    public async Task SaveAsync()
    {
        var data = CryptographicBuffer.ConvertStringToBinary(JsonSerializer.Serialize(this), BinaryStringEncoding.Utf8);
        var encrypted = await new DataProtectionProvider("LOCAL=user").ProtectAsync(data);
        LocalStore.Save(FileName, CryptographicBuffer.EncodeToBase64String(encrypted));
    }

    public static void Clear() => File.Delete(Path.Combine(LocalStore.DirectoryPath, FileName));
}
