using System.Security.Cryptography;
using System.Text;
using Avalonia.Media.Imaging;

namespace Dropnaut.App.Services;

/// <summary>
/// Loads remote images without blocking the UI: a disk cache (so nothing is downloaded twice),
/// an in-memory cache of decoded bitmaps, and decoding at display size, so a list with hundreds
/// of thumbnails uses very little memory.
/// </summary>
public sealed class ImageLoader : IDisposable
{
    private const int MemoryCapacity = 320;
    private const long MaxDownloadBytes = 6 * 1024 * 1024;
    private static readonly TimeSpan FailureMemory = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DiskLifetime = TimeSpan.FromDays(30);

    private readonly string _directory;
    private readonly HttpClient _client;
    private readonly SemaphoreSlim _downloads = new(6);
    private readonly Lock _gate = new();
    private readonly Dictionary<Key, LinkedListNode<Entry>> _memory = [];
    private readonly LinkedList<Entry> _recency = new();
    private readonly Dictionary<Key, Task<Bitmap?>> _inFlight = [];
    private readonly Dictionary<string, DateTime> _failures = new(StringComparer.Ordinal);
    private bool _disposed;

    /// <summary>
    /// Lets some addresses be served from files on this computer instead of the network: given an
    /// address it returns the file to show, or null for one that is fetched as usual.
    /// </summary>
    public Func<Uri, string?>? LocalSource { get; init; }

    public ImageLoader(string cacheDirectory)
    {
        _directory = cacheDirectory;
        // Dedicated client with no credentials: the images are public and never carry the token.
        _client = new HttpClient(new SocketsHttpHandler
        {
            UseCookies = false,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectTimeout = TimeSpan.FromSeconds(10),
        })
        {
            Timeout = TimeSpan.FromSeconds(25),
            DefaultRequestVersion = System.Net.HttpVersion.Version20,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        };
    }

    /// <summary>Returns the image if it is already decoded in memory.</summary>
    public Bitmap? TryGetCached(string url, int decodeWidth)
    {
        lock (_gate)
        {
            if (_memory.TryGetValue(new Key(url, decodeWidth), out var node))
            {
                _recency.Remove(node);
                _recency.AddFirst(node);
                return node.Value.Bitmap;
            }
        }

        return null;
    }

    /// <summary>Loads the image (memory → disk → network). Returns null if it could not be obtained.</summary>
    public Task<Bitmap?> LoadAsync(string url, int decodeWidth)
    {
        if (_disposed || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return Task.FromResult<Bitmap?>(null);
        }

        var key = new Key(url, decodeWidth);
        lock (_gate)
        {
            if (_memory.TryGetValue(key, out var node))
            {
                return Task.FromResult<Bitmap?>(node.Value.Bitmap);
            }

            if (_inFlight.TryGetValue(key, out var pending))
            {
                return pending;
            }

            if (_failures.TryGetValue(url, out var failedAt))
            {
                if (DateTime.UtcNow - failedAt < FailureMemory)
                {
                    return Task.FromResult<Bitmap?>(null);
                }

                _failures.Remove(url);
            }

            var task = Task.Run(() => LoadCoreAsync(uri, key));
            _inFlight[key] = task;
            return task;
        }
    }

    private async Task<Bitmap?> LoadCoreAsync(Uri uri, Key key)
    {
        Bitmap? bitmap = null;
        try
        {
            var file = await EnsureFileAsync(uri).ConfigureAwait(false);
            if (file is not null)
            {
                bitmap = Decode(file, key.Width);
                if (bitmap is null)
                {
                    // Corrupt file (an interrupted download, for example): discard it.
                    TryDelete(file);
                }
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or TaskCanceledException or UnauthorizedAccessException)
        {
        }

        lock (_gate)
        {
            _inFlight.Remove(key);
            if (bitmap is null)
            {
                _failures[key.Url] = DateTime.UtcNow;
            }
            else
            {
                _memory[key] = _recency.AddFirst(new Entry(key, bitmap));
                while (_memory.Count > MemoryCapacity && _recency.Last is { } oldest)
                {
                    // Not disposed explicitly: it may still be on screen; the GC will collect it.
                    _recency.RemoveLast();
                    _memory.Remove(oldest.Value.Key);
                }
            }
        }

        return bitmap;
    }

    private async Task<string?> EnsureFileAsync(Uri uri)
    {
        if (LocalSource?.Invoke(uri) is { } local)
        {
            return File.Exists(local) ? local : null;
        }

        var path = Path.Combine(_directory, FileNameFor(uri.AbsoluteUri));
        if (File.Exists(path))
        {
            return path;
        }

        await _downloads.WaitAsync().ConfigureAwait(false);
        try
        {
            if (File.Exists(path))
            {
                return path;
            }

            using var response = await _client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxDownloadBytes)
            {
                return null;
            }

            Directory.CreateDirectory(_directory);
            var temporary = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            try
            {
                await using (var target = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 16 * 1024, useAsync: true))
                await using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                {
                    var buffer = new byte[16 * 1024];
                    long total = 0;
                    int read;
                    while ((read = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
                    {
                        total += read;
                        if (total > MaxDownloadBytes)
                        {
                            return null;
                        }

                        await target.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                    }
                }

                File.Move(temporary, path, overwrite: true);
                return path;
            }
            finally
            {
                TryDelete(temporary);
            }
        }
        finally
        {
            _downloads.Release();
        }
    }

    private static Bitmap? Decode(string path, int width)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            return Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.HighQuality);
        }
        catch (Exception)
        {
            // The decoder throws assorted exception types when the data is not an image.
            return null;
        }
    }

    private static string FileNameFor(string url)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(url));
        return Convert.ToHexString(hash, 0, 16).ToLowerInvariant() + ".img";
    }

    /// <summary>Deletes images from disk that have gone unused for a long time. Meant to run in the background.</summary>
    public void PruneDisk()
    {
        try
        {
            if (!Directory.Exists(_directory))
            {
                return;
            }

            var limit = DateTime.UtcNow - DiskLifetime;
            foreach (var file in Directory.EnumerateFiles(_directory))
            {
                if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || File.GetLastWriteTimeUtc(file) < limit)
                {
                    TryDelete(file);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Drops the decoded images held by the memory cache. Those on screen stay alive because their
    /// control still references them; the rest are read back from disk when needed.
    /// </summary>
    public void TrimMemory()
    {
        lock (_gate)
        {
            _memory.Clear();
            _recency.Clear();
        }
    }

    /// <summary>Clears both the disk and memory caches. Returns the number of bytes freed.</summary>
    public long Clear()
    {
        lock (_gate)
        {
            _memory.Clear();
            _recency.Clear();
            _failures.Clear();
        }

        long freed = 0;
        try
        {
            if (Directory.Exists(_directory))
            {
                foreach (var file in Directory.EnumerateFiles(_directory))
                {
                    try
                    {
                        var length = new FileInfo(file).Length;
                        File.Delete(file);
                        freed += length;
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
        }
        catch (IOException)
        {
        }

        return freed;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _client.Dispose();
        _downloads.Dispose();
    }

    private readonly record struct Key(string Url, int Width);

    private sealed record Entry(Key Key, Bitmap Bitmap);
}
