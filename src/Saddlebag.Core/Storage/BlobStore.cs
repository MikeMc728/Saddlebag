using System.Security.Cryptography;

namespace Saddlebag.Core.Storage;

/// <summary>
/// Raw messages as plain .eml files, named by the SHA-256 of their bytes and never modified.
/// The same message seen in several folders, labels or accounts is stored once.
/// Layout: messages\ab\cd\abcd....eml
/// </summary>
public sealed class BlobStore
{
    private readonly string _root;

    public BlobStore(string? root = null) => _root = root ?? AppPaths.MessagesDir;

    public static string HashOf(ReadOnlySpan<byte> data) => Convert.ToHexStringLower(SHA256.HashData(data));

    public string PathFor(string hash) =>
        Path.Combine(_root, hash[..2], hash.Substring(2, 2), hash + ".eml");

    public bool Exists(string hash) => File.Exists(PathFor(hash));

    /// <summary>Stores the bytes (if not already there) and returns their hash.</summary>
    public string Put(byte[] data)
    {
        var hash = HashOf(data);
        var path = PathFor(hash);
        if (File.Exists(path)) return hash;

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + "." + Environment.ProcessId + ".tmp";
        File.WriteAllBytes(tmp, data);
        try
        {
            File.Move(tmp, path);
        }
        catch (IOException) when (File.Exists(path))
        {
            File.Delete(tmp); // another writer got there first; content is identical
        }
        return hash;
    }

    public Stream Open(string hash) =>
        new FileStream(PathFor(hash), FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024);

    public byte[] Read(string hash) => File.ReadAllBytes(PathFor(hash));

    public void Delete(string hash)
    {
        var path = PathFor(hash);
        if (File.Exists(path)) File.Delete(path);
    }
}
