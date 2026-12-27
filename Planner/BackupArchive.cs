using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Planner;

internal sealed record BackupFile(string Path, DateTimeOffset CreatedAt, string Kind, bool Encrypted);

internal sealed class BackupArchive(string directory)
{
    // v1: magic, little-endian header length, UTF-8 JSON header, then either
    // SHA-256 + JSON or salt + nonce + GCM tag + ciphertext. No compressed input.
    private static ReadOnlySpan<byte> Magic => "DAYCARRY1"u8;
    private const int MaxHeader = 1024;
    private const int MaxBytes = 32 * 1024 * 1024;
    private const int SaltSize = 16, NonceSize = 12, TagSize = 16;
    private const int EncryptedOverhead = SaltSize + NonceSize + TagSize;
    private sealed record Header(DateTimeOffset CreatedAt, string Kind, bool Encrypted, int Length);

    public string Folder { get; } = Path.Combine(directory, "Backups");

    public BackupFile Create(PlannerData data, string kind, string? password = null)
    {
        CloudJson.Validate(data);
        CheckKind(kind);
        var json = JsonSerializer.SerializeToUtf8Bytes(data, CloudJson.Options);
        try
        {
            CheckJson(json);
            var header = new Header(DateTimeOffset.Now, kind, !string.IsNullOrEmpty(password), json.Length);
            var metadata = JsonSerializer.SerializeToUtf8Bytes(header);
            var name = FormattableString.Invariant($"DayCarry-{kind}-{header.CreatedAt:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.daycarry");
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, name);
            PrivateFiles.Write(path, file =>
            {
                file.Write(Magic);
                Span<byte> length = stackalloc byte[2];
                BinaryPrimitives.WriteUInt16LittleEndian(length, checked((ushort)metadata.Length));
                file.Write(length);
                file.Write(metadata);
                if (header.Encrypted)
                    Encrypt(file, metadata, json, password!);
                else
                {
                    file.Write(Checksum(metadata, json));
                    file.Write(json);
                }
            }, overwrite: false);
            return new BackupFile(path, header.CreatedAt, kind, header.Encrypted);
        }
        finally { CryptographicOperations.ZeroMemory(json); }
    }

    public IReadOnlyList<BackupFile> List()
    {
        var backups = new List<BackupFile>();
        if (!Directory.Exists(Folder)) return backups;
        foreach (var path in Directory.EnumerateFiles(Folder, "*.daycarry"))
        {
            try
            {
                using var file = File.OpenRead(path);
                if (ReadHeader(file, out _) is { } header)
                    backups.Add(new BackupFile(path, header.CreatedAt, header.Kind, header.Encrypted));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // One damaged or locked file must not hide the other backups.
            }
        }
        return backups.OrderByDescending(b => b.CreatedAt).ToArray();
    }

    public bool IsEncrypted(string path)
    {
        using var file = File.OpenRead(path);
        return ReadHeader(file, out _)?.Encrypted == true;
    }

    public PlannerData Read(string path, string? password = null)
    {
        using var file = File.OpenRead(path);
        return Read(file, password, requireEncrypted: false);
    }

    public void CopyEncrypted(string name, string folder, string password, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        byte[] bytes;
        using (var source = File.OpenRead(Path.Combine(Folder, name)))
        {
            if (source.Length > Magic.Length + 2 + MaxHeader + EncryptedOverhead + MaxBytes)
                throw new InvalidDataException("백업 파일이 허용 크기를 초과합니다.");
            bytes = new byte[(int)source.Length];
            source.ReadExactly(bytes);
        }
        using (var snapshot = new MemoryStream(bytes, writable: false))
            _ = Read(snapshot, password, requireEncrypted: true);
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException("선택한 폴더를 열 수 없습니다. 이 PC의 백업은 저장했습니다.");
        var target = Path.Combine(folder, name);
        if (File.Exists(target))
        {
            using var existing = File.OpenRead(target);
            if (existing.Length == bytes.Length && SHA256.HashData(existing).AsSpan().SequenceEqual(SHA256.HashData(bytes)))
                return;
            throw new InvalidDataException("선택한 폴더에 같은 이름의 다른 백업이 있습니다.");
        }

        // The destination may be a virtual cloud drive. Only authenticated ciphertext is written there.
        var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            using (output)
            {
                output.Write(bytes);
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, target);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    private static PlannerData Read(Stream file, string? password, bool requireEncrypted)
    {
        var header = ReadHeader(file, out var metadata);
        if (requireEncrypted && (header is not { Encrypted: true } || string.IsNullOrWhiteSpace(password)))
            throw new InvalidDataException("선택한 폴더에는 비밀번호로 암호화된 백업만 저장할 수 있습니다.");
        var json = new byte[header?.Length ?? (int)file.Length];
        try
        {
            if (header is null)
                file.ReadExactly(json); // Legacy planner.json
            else if (header.Encrypted)
            {
                if (string.IsNullOrEmpty(password)) throw new InvalidDataException("백업 비밀번호를 입력해 주세요.");
                Decrypt(file, metadata, json, password);
            }
            else
            {
                var checksum = new byte[SHA256.HashSizeInBytes];
                file.ReadExactly(checksum);
                file.ReadExactly(json);
                if (!CryptographicOperations.FixedTimeEquals(checksum, Checksum(metadata, json)))
                    throw new InvalidDataException("백업 파일이 손상되었습니다.");
            }

            ReadOnlySpan<byte> bytes = json;
            if (bytes.StartsWith("\uFEFF"u8)) bytes = bytes[3..];
            CheckJson(bytes);
            var data = JsonSerializer.Deserialize<PlannerData>(bytes, CloudJson.Options)
                ?? throw new InvalidDataException("백업에 일정관리 기록이 없습니다.");
            CloudJson.Validate(data);
            return data;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("일정관리 기록 형식이 올바르지 않습니다.", e);
        }
        finally { CryptographicOperations.ZeroMemory(json); }
    }

    public void Prune(int days)
    {
        if (days <= 0) return;
        var now = DateTime.UtcNow;
        // Use the local file age. A renamed export or a different kind is never eligible.
        foreach (var backup in List())
        {
            if (backup.Kind == "자동" && Path.GetFileName(backup.Path).StartsWith("DayCarry-자동-", StringComparison.Ordinal)
                && (now - File.GetLastWriteTimeUtc(backup.Path)).TotalDays >= days)
                File.Delete(backup.Path);
        }
    }

    private static Header? ReadHeader(Stream file, out byte[] metadata)
    {
        metadata = [];
        if (file.Length < 2 || file.Length > Magic.Length + 2 + MaxHeader + EncryptedOverhead + MaxBytes)
            throw new InvalidDataException("백업 파일이 비어 있거나 32MB를 초과합니다.");

        Span<byte> prefix = stackalloc byte[Magic.Length + 2];
        int read = file.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
        if (!prefix[..read].StartsWith("DAYCARRY"u8))
        {
            if (file.Length > MaxBytes) throw new InvalidDataException("기록 파일이 32MB를 초과합니다.");
            file.Position = 0;
            return null;
        }
        if (read != prefix.Length || !prefix.StartsWith(Magic))
            throw new InvalidDataException("지원하지 않거나 손상된 백업 파일입니다.");

        int length = BinaryPrimitives.ReadUInt16LittleEndian(prefix[Magic.Length..]);
        if (length is 0 or > MaxHeader || length > file.Length - file.Position)
            throw new InvalidDataException("백업 정보가 손상되었습니다.");
        metadata = new byte[length];
        file.ReadExactly(metadata);
        Header? header;
        try
        {
            CloudJson.CheckFields(metadata);
            header = JsonSerializer.Deserialize<Header>(metadata);
        }
        catch (JsonException e) { throw new InvalidDataException("백업 정보를 읽을 수 없습니다.", e); }
        if (header is null || header.CreatedAt == default || header.Length is <= 0 or > MaxBytes)
            throw new InvalidDataException("백업 정보가 올바르지 않습니다.");
        CheckKind(header.Kind);
        int overhead = header.Encrypted ? EncryptedOverhead : SHA256.HashSizeInBytes;
        if (file.Length - file.Position != overhead + header.Length)
            throw new InvalidDataException("백업 파일 크기가 올바르지 않습니다.");
        return header;
    }

    private static void CheckKind(string kind)
    {
        if (string.IsNullOrWhiteSpace(kind) || kind.Length > 32 || kind.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("백업 종류가 올바르지 않습니다.");
    }

    // Check shape before deserializing. PlannerData has defaults even for unrelated JSON objects.
    private static void CheckJson(ReadOnlySpan<byte> json)
    {
        if (json.Length > MaxBytes) throw new InvalidDataException("기록 파일이 32MB를 초과합니다.");
        var fields = CloudJson.CheckFields(json);
        if (!fields.Contains("Version") || !fields.Overlaps(["Schedule", "Wishes", "Journal", "Ideas"]))
            throw new InvalidDataException("일정관리 기록 파일이 아닙니다.");
    }

    private static byte[] Checksum(byte[] metadata, byte[] json)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(metadata);
        hash.AppendData(json);
        return hash.GetHashAndReset();
    }

    private static AesGcm Cipher(string password, byte[] salt)
    {
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, 600_000, HashAlgorithmName.SHA256, 32);
        try { return new AesGcm(key, TagSize); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static void Encrypt(Stream file, byte[] metadata, byte[] json, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var ciphertext = new byte[json.Length];
        using var cipher = Cipher(password, salt);
        cipher.Encrypt(nonce, json, ciphertext, tag, metadata);
        file.Write(salt);
        file.Write(nonce);
        file.Write(tag);
        file.Write(ciphertext);
    }

    private static void Decrypt(Stream file, byte[] metadata, byte[] json, string password)
    {
        var salt = new byte[SaltSize];
        var nonce = new byte[NonceSize];
        var tag = new byte[TagSize];
        var ciphertext = new byte[json.Length];
        file.ReadExactly(salt);
        file.ReadExactly(nonce);
        file.ReadExactly(tag);
        file.ReadExactly(ciphertext);
        using var cipher = Cipher(password, salt);
        try { cipher.Decrypt(nonce, ciphertext, tag, json, metadata); }
        catch (CryptographicException e)
        {
            throw new InvalidDataException("백업 비밀번호가 맞지 않거나 파일이 손상되었습니다.", e);
        }
    }
}
