using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MouseBridge;

internal sealed class Config
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MouseBridge", "config.json");

    /// <summary>Empty: wait for the other machine. Otherwise: connect to it.</summary>
    public string PeerAddress { get; set; } = "";
    public Side Side { get; set; } = Side.Right;
    /// <summary>The pairing code, encrypted by Windows for this user.</summary>
    public string ProtectedCode { get; set; } = "";

    public string GetCode()
    {
        if (ProtectedCode == "") return "";
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                Convert.FromBase64String(ProtectedCode), null, DataProtectionScope.CurrentUser));
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return "";
        }
    }

    public void SetCode(string code) => ProtectedCode = Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(code), null, DataProtectionScope.CurrentUser));

    public static Config Load()
    {
        try
        {
            return JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
    }
}
