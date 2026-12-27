using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ControlFS.Core.Contracts;
using ControlFS.Core.Models;

namespace ControlFS.Infrastructure.Updates;

/// <summary>
/// Verifica a assinatura ECDSA P-256/SHA-256 (formato IEEE P1363, em base64) sobre os bytes EXATOS do manifesto e só
/// então interpreta o JSON. A assinatura vale se conferir com qualquer chave confiável de <see cref="UpdateTrust"/>
/// (rotação, #86); chaves que não são P-256 nunca são usadas. Qualquer campo inesperado ou fora do formato é recusado.
/// </summary>
public static class ManifestVerifier
{
    public const int MaxManifestBytes = 64 * 1024;
    public const int MaxSignatureBytes = 1024;
    private const string P256Oid = "1.2.840.10045.3.1.7";

    public static UpdateManifest Verify(ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> signatureFile, UpdateTrust trust)
    {
        if (!IsSignedByTrustedKey(manifest, signatureFile, trust))
            throw new UpdateException("Invalid manifest signature: update rejected.");
        return Parse(manifest, trust);
    }

    /// <summary>
    /// A assinatura confere com alguma chave confiável. Tamanhos e formato inválidos lançam <see cref="UpdateException"/>;
    /// assinatura bem formada que nenhuma chave confere devolve false (o serviço tenta então uma release anterior, que
    /// ainda pode ter sido assinada por uma chave que esta cópia conhece).
    /// </summary>
    public static bool IsSignedByTrustedKey(ReadOnlySpan<byte> manifest, ReadOnlySpan<byte> signatureFile, UpdateTrust trust)
    {
        if (manifest.Length == 0 || manifest.Length > MaxManifestBytes || signatureFile.Length > MaxSignatureBytes)
            throw new UpdateException("Update manifest has an invalid size.");
        if (trust.PublicKeysPem.Count is 0 or > UpdateTrust.MaxTrustedKeys)
            throw new UpdateException("Invalid update key configuration.");

        byte[] signature;
        try { signature = Convert.FromBase64String(Encoding.ASCII.GetString(signatureFile).Trim()); }
        catch (FormatException ex) { throw new UpdateException("Manifest signature is in an invalid format.", ex); }
        if (signature.Length != 64) throw new UpdateException("Manifest signature is in an invalid format.");

        foreach (var pem in trust.PublicKeysPem)
        {
            using var ecdsa = ECDsa.Create();
            try
            {
                ecdsa.ImportFromPem(pem);
            }
            catch (Exception ex) when (ex is ArgumentException or CryptographicException)
            {
                continue; // chave malformada nunca confere nada
            }
            if (ecdsa.ExportParameters(includePrivateParameters: false).Curve.Oid.Value != P256Oid) continue;
            if (ecdsa.VerifyData(manifest, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)) return true;
        }
        return false;
    }

    private static UpdateManifest Parse(ReadOnlySpan<byte> manifest, UpdateTrust trust)
    {
        try
        {
            using var doc = JsonDocument.Parse(manifest.ToArray(), new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.GetProperty("schema").GetInt32() != 1) throw new UpdateException("Unsupported manifest version.");
            if (root.GetProperty("product").GetString() != "ControlFS") throw new UpdateException("Manifest is for a different product.");
            var repository = root.GetProperty("repository").GetString();
            if (!string.Equals(repository, trust.Repository, StringComparison.Ordinal)) throw new UpdateException("Manifest is for a different repository.");
            if (!ReleaseVersion.TryParse(root.GetProperty("version").GetString(), out var version)) throw new UpdateException("Invalid version in manifest.");
            DateTimeOffset? releasedAt = root.TryGetProperty("releasedAt", out var r) && r.TryGetDateTimeOffset(out var at) ? at : null;
            var installer = Asset(root.GetProperty("installer"));
            if (installer.Name != UpdateTrust.InstallerAssetName) throw new UpdateException("Unexpected installer name in manifest.");
            var portable = root.TryGetProperty("portable", out var p) ? Asset(p) : null;
            return new UpdateManifest(version, repository!, releasedAt, installer, portable,
                $"https://github.com/{trust.Repository}/releases/tag/v{version}");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new UpdateException("Malformed update manifest.", ex);
        }
    }

    private static ReleaseAsset Asset(JsonElement e)
    {
        var name = e.GetProperty("name").GetString() ?? string.Empty;
        var size = e.GetProperty("size").GetInt64();
        var sha = e.GetProperty("sha256").GetString() ?? string.Empty;
        if (name.Length is 0 or > 128 || name.IndexOfAny(['/', '\\', ':']) >= 0 || name.StartsWith('.'))
            throw new UpdateException("Invalid file name in manifest.");
        if (size <= 0 || size > UpdateTrust.MaxInstallerBytes) throw new UpdateException("Invalid size in manifest.");
        if (sha.Length != 64 || !sha.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f')) throw new UpdateException("Invalid SHA-256 in manifest.");
        return new ReleaseAsset(name, size, sha);
    }
}
