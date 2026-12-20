using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Saddlebag.Core.Import;

public sealed class PrimaryPasswordRequiredException() : Exception("Thunderbird's saved passwords are protected by a primary password");

/// <summary>
/// Decrypts Thunderbird/Firefox saved logins (logins.json + key4.db), the same way NSS does.
/// Works when no primary password is set, or when you supply it.
/// </summary>
public sealed class NssPasswordDecryptor
{
    private const string OidPbes2 = "1.2.840.113549.1.5.13";
    private const string OidPbeSha1TripleDes = "1.2.840.113549.1.12.5.1.3";
    private const string OidTripleDesCbc = "1.2.840.113549.3.7";
    private const string OidAes256Cbc = "2.16.840.1.101.3.4.1.42";
    private static readonly byte[] KeyId = Convert.FromHexString("F8000000000000000000000000000001");

    // Newer NSS keeps more than one key in key4.db (the old 3DES one plus an AES-256 one); each login names its key by id.
    private readonly byte[] _key;
    private readonly Dictionary<string, byte[]> _keysById;

    private NssPasswordDecryptor(byte[] key, Dictionary<string, byte[]> keysById)
    {
        _key = key;
        _keysById = keysById;
    }

    public sealed record Login(string Hostname, string UserName, string Password);

    public static NssPasswordDecryptor Open(string profileDir, string primaryPassword = "")
    {
        var key4 = Path.Combine(profileDir, "key4.db");
        if (!File.Exists(key4)) throw new FileNotFoundException("No key4.db in the Thunderbird profile", key4);

        // Thunderbird may be running and holding the file: work on a copy.
        var tmpDir = Path.Combine(AppPaths.TempDir, "tb-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            var copy = Path.Combine(tmpDir, "key4.db");
            File.Copy(key4, copy);
            foreach (var ext in new[] { "-wal", "-journal" })
                if (File.Exists(key4 + ext)) File.Copy(key4 + ext, copy + ext);

            using var c = new SqliteConnection($"Data Source={copy};Mode=ReadOnly;Pooling=False");
            c.Open();

            byte[] globalSalt, check;
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT item1, item2 FROM metadata WHERE id = 'password'";
                using var r = cmd.ExecuteReader();
                if (!r.Read()) throw new InvalidDataException("key4.db has no password metadata");
                globalSalt = (byte[])r[0];
                check = (byte[])r[1];
            }

            var pw = Encoding.UTF8.GetBytes(primaryPassword);
            byte[] checkPlain;
            try { checkPlain = DecryptPbe(check, globalSalt, pw); }
            catch (CryptographicException) { throw new PrimaryPasswordRequiredException(); }
            if (!Encoding.ASCII.GetString(checkPlain).StartsWith("password-check"))
                throw new PrimaryPasswordRequiredException();

            byte[]? encryptedKey = null;
            var keysById = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT a11, a102 FROM nssPrivate";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    if (r.IsDBNull(0)) continue;
                    var id = r.IsDBNull(1) ? [] : (byte[])r[1];
                    var enc = (byte[])r[0];
                    if (encryptedKey is null || id.AsSpan().SequenceEqual(KeyId)) encryptedKey = enc;
                    if (id.Length == 0) continue;
                    try { keysById[Convert.ToHexString(id)] = DecryptPbe(enc, globalSalt, pw); }
                    catch (Exception ex) when (ex is CryptographicException or AsnContentException or InvalidDataException) { }
                }
            }
            if (encryptedKey is null) throw new InvalidDataException("key4.db has no private key");

            SqliteConnection.ClearAllPools();
            return new NssPasswordDecryptor(DecryptPbe(encryptedKey, globalSalt, pw), keysById);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(tmpDir, true); } catch (IOException) { }
        }
    }

    public List<Login> ReadLogins(string profileDir)
    {
        var path = Path.Combine(profileDir, "logins.json");
        var result = new List<Login>();
        if (!File.Exists(path)) return result;

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (!doc.RootElement.TryGetProperty("logins", out var logins)) return result;
        foreach (var l in logins.EnumerateArray())
        {
            try
            {
                var host = l.GetProperty("hostname").GetString() ?? "";
                var user = DecryptField(l.GetProperty("encryptedUsername").GetString()!);
                var pass = DecryptField(l.GetProperty("encryptedPassword").GetString()!);
                result.Add(new Login(host, user, pass));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or AsnContentException or KeyNotFoundException)
            {
                // skip entries we can't read
            }
        }
        return result;
    }

    private string DecryptField(string b64)
    {
        var reader = new AsnReader(Convert.FromBase64String(b64), AsnEncodingRules.BER);
        var seq = reader.ReadSequence();
        var keyId = seq.ReadOctetString();
        var alg = seq.ReadSequence();
        var oid = alg.ReadObjectIdentifier();
        var iv = alg.ReadOctetString();
        var ct = seq.ReadOctetString();

        var key = _keysById.GetValueOrDefault(Convert.ToHexString(keyId)) ?? _key;
        var need = oid switch { OidTripleDesCbc => 24, OidAes256Cbc => 32, _ => 0 };
        if (need == 0) throw new CryptographicException("Unknown login cipher " + oid);
        if (key.Length < need) throw new CryptographicException($"No {need}-byte key for this login in key4.db");

        byte[] plain = oid == OidTripleDesCbc ? TripleDesCbc(key[..24], iv, ct) : AesCbc(key[..32], iv, ct);
        return Encoding.UTF8.GetString(Unpad(plain));
    }

    private static byte[] DecryptPbe(byte[] der, byte[] globalSalt, byte[] password)
    {
        var reader = new AsnReader(der, AsnEncodingRules.BER);
        var seq = reader.ReadSequence();
        var alg = seq.ReadSequence();
        var oid = alg.ReadObjectIdentifier();

        if (oid == OidPbes2)
        {
            var p = alg.ReadSequence();
            var kdf = p.ReadSequence();
            kdf.ReadObjectIdentifier(); // PBKDF2
            var kp = kdf.ReadSequence();
            var salt = kp.ReadOctetString();
            var iterations = (int)kp.ReadInteger();
            var keyLength = kp.HasData && kp.PeekTag().HasSameClassAndValue(Asn1Tag.Integer) ? (int)kp.ReadInteger() : 32;
            var enc = p.ReadSequence();
            enc.ReadObjectIdentifier(); // aes256-CBC
            var ivPart = enc.ReadOctetString();
            var ct = seq.ReadOctetString();

            var k = SHA1.HashData([.. globalSalt, .. password]);
            var key = Rfc2898DeriveBytes.Pbkdf2(k, salt, iterations, HashAlgorithmName.SHA256, keyLength);
            // NSS stores a 14-byte IV; the real IV is the DER OCTET STRING header (04 0E) plus those bytes.
            var iv = ivPart.Length == 14 ? [0x04, 0x0E, .. ivPart] : ivPart;
            return Unpad(AesCbc(key, iv, ct));
        }

        if (oid == OidPbeSha1TripleDes)
        {
            var p = alg.ReadSequence();
            var entrySalt = p.ReadOctetString();
            var ct = seq.ReadOctetString();

            var hp = SHA1.HashData([.. globalSalt, .. password]);
            var pes = new byte[20];
            entrySalt.CopyTo(pes, 0);
            var chp = SHA1.HashData([.. hp, .. entrySalt]);
            byte[] pesSalt = [.. pes, .. entrySalt];
            var k1 = HMACSHA1.HashData(chp, pesSalt);
            var tk = HMACSHA1.HashData(chp, pes);
            byte[] tkSalt = [.. tk, .. entrySalt];
            var k2 = HMACSHA1.HashData(chp, tkSalt);
            byte[] k = [.. k1, .. k2];
            return Unpad(TripleDesCbc(k[..24], k[^8..], ct));
        }

        throw new CryptographicException("Unknown key4.db algorithm " + oid);
    }

    private static byte[] AesCbc(byte[] key, byte[] iv, byte[] ct)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.DecryptCbc(ct, iv, PaddingMode.None);
    }

    private static byte[] TripleDesCbc(byte[] key, byte[] iv, byte[] ct)
    {
        using var des = TripleDES.Create();
        des.Key = key;
        return des.DecryptCbc(ct, iv, PaddingMode.None);
    }

    private static byte[] Unpad(byte[] data)
    {
        if (data.Length == 0) return data;
        int pad = data[^1];
        if (pad < 1 || pad > 16 || pad > data.Length) return data;
        for (int i = data.Length - pad; i < data.Length; i++)
            if (data[i] != pad) return data;
        return data[..^pad];
    }
}
