using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DropPilot.Core.Auth;

/// <summary>Session data that is stored encrypted. The token is never written in clear text.</summary>
public sealed class StoredSession
{
    public required string AccessToken { get; init; }

    /// <summary>Device identifier sent along with every request.</summary>
    public required string DeviceId { get; init; }

    public string? UserId { get; init; }

    public string? Login { get; init; }

    public DateTimeOffset SavedAt { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(StoredSession))]
internal sealed partial class SessionJsonContext : JsonSerializerContext;

/// <summary>
/// Persists the session encrypted with DPAPI at user scope: only the same Windows account,
/// on this machine, can decrypt it.
/// </summary>
public sealed class SessionStore
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes(AppInfo.Name + ".session.v1");

    private readonly string _path;

    public SessionStore(string path)
    {
        _path = path;
    }

    public bool Exists => File.Exists(_path);

    public StoredSession? Load()
    {
        byte[]? clear = null;
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            var cipher = File.ReadAllBytes(_path);
            clear = ProtectedData.Unprotect(cipher, Entropy, DataProtectionScope.CurrentUser);
            var session = JsonSerializer.Deserialize(clear, SessionJsonContext.Default.StoredSession);
            return session is null || string.IsNullOrEmpty(session.AccessToken) ? null : session;
        }
        catch (CryptographicException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            if (clear is not null)
            {
                CryptographicOperations.ZeroMemory(clear);
            }
        }
    }

    public void Save(StoredSession session)
    {
        var clear = JsonSerializer.SerializeToUtf8Bytes(session, SessionJsonContext.Default.StoredSession);
        try
        {
            var cipher = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser);
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = _path + ".tmp";
            File.WriteAllBytes(temp, cipher);
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
        }
    }

    public void Clear()
    {
        try
        {
            File.Delete(_path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
