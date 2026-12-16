using System.Security.Cryptography;

namespace Kiosk.Core;

/// <summary>Yangilanish paketini tekshirish: SHA-256 va ECDSA P-256 imzo (DER, tools/sign-release.mjs chiqaradi).</summary>
public static class UpdateVerifier
{
    public static string Sha256Hex(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>Paket ochiq kalitga mos shaxsiy kalit bilan imzolanganini tekshiradi.</summary>
    public static bool VerifySignature(string filePath, string signatureBase64, string publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(signatureBase64) || string.IsNullOrWhiteSpace(publicKeyPem)) return false;
        try
        {
            var signature = Convert.FromBase64String(signatureBase64.Trim());
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(publicKeyPem);
            using var stream = File.OpenRead(filePath);
            return ecdsa.VerifyData(stream, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    /// <summary>"1.10.0" va "1.2.0" ni son sifatida solishtiradi. Noto'g'ri satr 0.0.0 deb olinadi.</summary>
    public static int CompareVersions(string a, string b)
    {
        var pa = Parse(a);
        var pb = Parse(b);
        for (var i = 0; i < 3; i++)
        {
            if (pa[i] != pb[i]) return pa[i].CompareTo(pb[i]);
        }
        return 0;
    }

    private static int[] Parse(string version)
    {
        var result = new int[3];
        var core = version.Split('+', '-')[0].Split('.');
        for (var i = 0; i < 3 && i < core.Length; i++) int.TryParse(core[i], out result[i]);
        return result;
    }
}
