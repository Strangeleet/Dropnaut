using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dropnaut.Core.Auth;

/// <summary>Session data that is stored encrypted. The token is never written in clear text.</summary>
public sealed class StoredSession
{
    public required string AccessToken { get; init; }

    /// <summary>Device identifier sent along with every request.</summary>
    public required string DeviceId { get; init; }

    public string? UserId { get; init; }

    public string? Login { get; init; }

    /// <summary>The client the token was issued for.</summary>
    public string? ClientId { get; init; }

    /// <summary>The key to renew the token when it expires, for the sessions that come with one.</summary>
    public string? RefreshToken { get; init; }

    public DateTimeOffset SavedAt { get; init; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(StoredSession))]
internal sealed partial class SessionJsonContext : JsonSerializerContext;

/// <summary>
/// Persists the session encrypted with DPAPI at user scope: only the same Windows account,
/// on this machine, can decrypt it. The app's name is part of the key, so a session saved under
/// an earlier name of the app is read with that name and saved again under the current one.
/// </summary>
public sealed class SessionStore
{
    private readonly string _path;
    private readonly byte[] _entropy;
    private readonly byte[][] _formerEntropies;

    public SessionStore(string path)
        : this(path, AppInfo.Name, AppInfo.PreviousNames)
    {
    }

    internal SessionStore(string path, string appName, IEnumerable<string> formerNames)
    {
        _path = path;
        _entropy = EntropyFor(appName);
        _formerEntropies = [.. formerNames.Select(EntropyFor)];
    }

    private static byte[] EntropyFor(string appName) => Encoding.UTF8.GetBytes(appName + ".session.v1");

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
            clear = Unprotect(cipher, out var underFormerName);
            var session = JsonSerializer.Deserialize(clear, SessionJsonContext.Default.StoredSession);
            if (session is null || string.IsNullOrEmpty(session.AccessToken))
            {
                return null;
            }

            if (underFormerName)
            {
                SaveAgain(session);
            }

            return session;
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
            var cipher = ProtectedData.Protect(clear, _entropy, DataProtectionScope.CurrentUser);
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

    private byte[] Unprotect(byte[] cipher, out bool underFormerName)
    {
        underFormerName = false;
        try
        {
            return ProtectedData.Unprotect(cipher, _entropy, DataProtectionScope.CurrentUser);
        }
        catch (CryptographicException) when (_formerEntropies.Length > 0)
        {
            foreach (var entropy in _formerEntropies)
            {
                try
                {
                    var clear = ProtectedData.Unprotect(cipher, entropy, DataProtectionScope.CurrentUser);
                    underFormerName = true;
                    return clear;
                }
                catch (CryptographicException)
                {
                }
            }

            throw;
        }
    }

    // The session just read is good either way: failing to rewrite the file must not lose it.
    private void SaveAgain(StoredSession session)
    {
        try
        {
            Save(session);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CryptographicException)
        {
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
