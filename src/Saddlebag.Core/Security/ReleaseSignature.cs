using System.Security.Cryptography;

namespace Saddlebag.Core.Security;

/// <summary>
/// Signs and checks release downloads (ECDSA P-256 over SHA-256). The private key stays with whoever makes releases;
/// the app carries only the public key, so a download that was swapped or altered anywhere on the way is refused.
/// A signature file holds the signature as base64 text.
/// </summary>
public static class ReleaseSignature
{
    /// <summary>A new key pair: the private key as PEM (keep it secret, back it up) and the public key as base64 (goes in the app).</summary>
    public static (string PrivatePem, string PublicBase64) NewKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key.ExportPkcs8PrivateKeyPem(), Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    public static string PublicKeyOf(string privatePem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(privatePem);
        return Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    }

    public static string Sign(Stream data, string privatePem)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(privatePem);
        return Convert.ToBase64String(key.SignData(data, HashAlgorithmName.SHA256));
    }

    /// <summary>True only for an intact file signed by the private half of <paramref name="publicKeyBase64"/>.</summary>
    public static bool Verify(Stream data, string signatureBase64, string publicKeyBase64)
    {
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
            return key.VerifyData(data, Convert.FromBase64String(signatureBase64.Trim()), HashAlgorithmName.SHA256);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return false;
        }
    }
}
