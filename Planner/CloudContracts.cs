using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace Planner;

[Flags]
internal enum SyncScope { None=0, Schedule=1, Wishes=2, Journal=4, Ideas=8, Settings=16, Records=15, All=31 }

internal sealed record RemoteSnapshot(PlannerData Data, string Revision)
{
    public bool Exists { get; init; } = true;
}

internal interface ICloudProvider
{
    string DisplayName { get; }
    string Account { get; }
    string Identity { get; }
    bool Connected { get; }
    Task<bool> ConnectAsync(Window owner, CancellationToken token);
    void Disconnect();
    Task<RemoteSnapshot> ReadAsync(SyncScope scope, CancellationToken token);
    Task WriteAsync(RemoteSnapshot original, PlannerData merged, SyncScope scope, CancellationToken token);
}

// The local Windows profile owns the credentials. No token is part of PlannerData.
internal sealed class SecretStore(string directory)
{
    private string FileName(string name) => Path.Combine(directory, "Private",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name))) + ".dat");

    public T? Read<T>(string name) where T : class
    {
        var path = FileName(name);
        if (!File.Exists(path)) return null;
        try
        {
            var json = ProtectedData.Unprotect(File.ReadAllBytes(path), Encoding.UTF8.GetBytes(name), DataProtectionScope.CurrentUser);
            try { return JsonSerializer.Deserialize<T>(json, CloudJson.Options); }
            finally { CryptographicOperations.ZeroMemory(json); }
        }
        catch (Exception e) when (e is JsonException or CryptographicException)
        {
            throw new InvalidDataException("저장된 연결 정보를 열 수 없습니다. Windows 계정을 확인하거나 다시 연결하세요.", e);
        }
    }

    public void Write<T>(string name, T value) where T : class
    {
        var path = FileName(name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = JsonSerializer.SerializeToUtf8Bytes(value, CloudJson.Options);
        try
        {
            var encrypted = ProtectedData.Protect(json, Encoding.UTF8.GetBytes(name), DataProtectionScope.CurrentUser);
            PrivateFiles.Write(path, file => file.Write(encrypted), overwrite: true);
        }
        finally { CryptographicOperations.ZeroMemory(json); }
    }

    public void Delete(string name) => File.Delete(FileName(name));
}
