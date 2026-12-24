using System.Security.Cryptography;
using System.Text.Json;
using Modulus.Cryptography.Internal;

namespace Modulus.Cryptography;

/// <summary>A data key as it is stored: sealed to the recipient's public key, so the store never sees the key itself.</summary>
/// <param name="KeyId">The key's name, written into every value it encrypts.</param>
/// <param name="CreatedAt">When the key was made. The newest key encrypts; all keys still decrypt.</param>
/// <param name="Envelope">The data key in a <see cref="HybridEnvelope"/>.</param>
public sealed record WrappedDataKey(string KeyId, DateTimeOffset CreatedAt, byte[] Envelope);

/// <summary>Where wrapped data keys are kept. The keys are encrypted, so a file, a table or a blob container is all it takes.</summary>
public interface IDataKeyRingStore
{
    /// <summary>All keys, oldest first.</summary>
    IReadOnlyList<WrappedDataKey> Load();

    /// <summary>
    /// Adds a key. Never rewrites or removes an existing one, and keeps every key when several processes add at once: a
    /// lost key makes the values encrypted under it unreadable for good.
    /// </summary>
    void Add(WrappedDataKey key);
}

/// <summary>A key ring in memory. For tests and short-lived tools: the keys are gone when the process ends.</summary>
public sealed class InMemoryDataKeyRingStore : IDataKeyRingStore
{
    private readonly List<WrappedDataKey> _keys = [];
    private readonly Lock _gate = new();

    /// <inheritdoc />
    public IReadOnlyList<WrappedDataKey> Load()
    {
        lock (_gate)
            return [.. _keys];
    }

    /// <inheritdoc />
    public void Add(WrappedDataKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
            _keys.Add(key);
    }
}

/// <summary>
/// A key ring in one JSON file. Writes go to a temporary file first, so a crash never leaves a half-written ring, and are
/// serialized across processes with a <c>.lock</c> file beside it. The file system must honour file locks: on a network share
/// that does not, create and rotate keys from one job.
/// </summary>
public sealed class FileDataKeyRingStore(string path) : IDataKeyRingStore
{
    private readonly Lock _gate = new();

    private sealed record Entry(string KeyId, DateTimeOffset CreatedAt, string Envelope);

    /// <inheritdoc />
    public IReadOnlyList<WrappedDataKey> Load()
    {
        lock (_gate)
            return Read();
    }

    /// <inheritdoc />
    public void Add(WrappedDataKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        lock (_gate)
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            using var exclusive = LockAcrossProcesses();
            var keys = Read().ToList();
            if (keys.Any(k => k.KeyId == key.KeyId))
                throw new InvalidOperationException($"The key ring already has a key named '{key.KeyId}'.");
            keys.Add(key);
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(keys.Select(k => new Entry(k.KeyId, k.CreatedAt, Convert.ToBase64String(k.Envelope)))));
            WhenNotInUse(() =>
            {
                File.Move(temporary, path, overwrite: true);
                return true;
            });
        }
    }

    private FileStream LockAcrossProcesses()
    {
        var deadline = Environment.TickCount64 + 30_000;
        while (true)
        {
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (Environment.TickCount64 < deadline)
            {
                Thread.Sleep(20);
            }
        }
    }

    // Readers take no lock, and on Windows a file that another process (or a virus scanner) has open cannot be replaced, nor
    // opened while it is being replaced. Both pass in milliseconds; a real permission problem still surfaces after the deadline.
    private static T WhenNotInUse<T>(Func<T> action)
    {
        var deadline = Environment.TickCount64 + 30_000;
        while (true)
        {
            try
            {
                return action();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(20);
            }
        }
    }

    private List<WrappedDataKey> Read()
    {
        if (!File.Exists(path))
            return [];
        var entries = JsonSerializer.Deserialize<List<Entry>>(WhenNotInUse(() => File.ReadAllText(path))) ?? [];
        return entries.Select(e => new WrappedDataKey(e.KeyId, e.CreatedAt, Convert.FromBase64String(e.Envelope))).OrderBy(k => k.CreatedAt).ToList();
    }
}

/// <summary>
/// The data keys behind field encryption. Each is a random AES-256 key, sealed to the recipient's public key in the store and opened
/// with the private key when the application starts. <see cref="Rotate"/> adds a new key; the older ones stay so values encrypted
/// under them still read.
/// </summary>
public interface IDataKeyRing
{
    /// <summary>The key that encrypts new values. Creates the first key when the ring is empty and creating is allowed.</summary>
    string CurrentKeyId { get; }

    /// <summary>Every key the ring can decrypt with, oldest first.</summary>
    IReadOnlyList<string> KeyIds { get; }

    /// <summary>Adds a new current key and returns its id. Run it once from a migrator job or an operator tool, not from every replica.</summary>
    string Rotate();
}

internal sealed class DataKeyRing(IDataKeyRingStore store, string recipientPublicKey, string recipientPrivateKey, bool createWhenEmpty, TimeProvider clock)
    : IDataKeyRing
{
    private readonly Lock _gate = new();
    private Dictionary<string, byte[]>? _keys;
    private List<string> _order = [];

    public string CurrentKeyId
    {
        get
        {
            lock (_gate)
            {
                Ensure();
                // Another process may have created the first key since the ring was loaded.
                if (_order.Count == 0)
                    Reload();
                if (_order.Count == 0)
                {
                    if (!createWhenEmpty)
                        throw new InvalidOperationException(
                            "The data key ring is empty. Create its first key once (IDataKeyRing.Rotate) before the application encrypts, or set CreateKeyRingIfMissing.");
                    AddKey();
                }
                return _order[^1];
            }
        }
    }

    public IReadOnlyList<string> KeyIds
    {
        get
        {
            lock (_gate)
            {
                Ensure();
                return [.. _order];
            }
        }
    }

    public string Rotate()
    {
        lock (_gate)
        {
            Ensure();
            return AddKey();
        }
    }

    /// <summary>The key bytes for <paramref name="keyId"/>. Internal: raw keys never leave this assembly.</summary>
    public byte[] Get(string keyId)
    {
        lock (_gate)
        {
            Ensure();
            if (_keys!.TryGetValue(keyId, out var key))
                return key;
            // Another replica may have rotated: look again before giving up.
            Reload();
            return _keys.TryGetValue(keyId, out key) ? key : throw new CryptographicException($"The data key '{keyId}' is not in the key ring.");
        }
    }

    private void Ensure()
    {
        if (_keys is null)
            Reload();
    }

    private void Reload()
    {
        var keys = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var wrapped in store.Load().OrderBy(k => k.CreatedAt))
        {
            keys[wrapped.KeyId] = HybridEnvelope.Open(recipientPrivateKey, wrapped.Envelope, Aad(wrapped.KeyId));
            order.Add(wrapped.KeyId);
        }
        _keys = keys;
        _order = order;
    }

    private string AddKey()
    {
        var created = clock.GetUtcNow();
        // Random, not a count: two processes that add a key at the same time must not give different keys one name.
        var id = "k" + created.ToString("yyMMdd", System.Globalization.CultureInfo.InvariantCulture) + "-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var key = RandomNumberGenerator.GetBytes(32);
        store.Add(new WrappedDataKey(id, created, HybridEnvelope.Seal(recipientPublicKey, key, Aad(id))));
        _keys![id] = key;
        _order.Add(id);
        return id;
    }

    private static byte[] Aad(string keyId) => System.Text.Encoding.UTF8.GetBytes("modulus.data-key.v1|" + keyId);
}
