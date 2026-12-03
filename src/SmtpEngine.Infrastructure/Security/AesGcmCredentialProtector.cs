using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using SmtpEngine.Application.Abstractions;

namespace SmtpEngine.Infrastructure.Security;

/// <summary>
/// Keys for encrypting SMTP passwords at rest. Section "SmtpEngine:Security:CredentialEncryption".
/// The key material must come from a secret store / environment variable
/// (e.g. SmtpEngine__Security__CredentialEncryption__Keys__k1), never from a committed appsettings file.
/// </summary>
public sealed class CredentialEncryptionOptions
{
    public const string SectionName = "SmtpEngine:Security:CredentialEncryption";

    /// <summary>Key used for new encryptions. Older keys stay in <see cref="Keys"/> so existing values can still be decrypted (rotation).</summary>
    [Required]
    public string ActiveKeyId { get; set; } = string.Empty;

    /// <summary>Key id → base64-encoded 256-bit key.</summary>
    public Dictionary<string, string> Keys { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// AES-256-GCM authenticated encryption. Stored format: <c>v1:{keyId}:{base64(nonce ‖ tag ‖ ciphertext)}</c>.
/// A fresh random 96-bit nonce per value; the key id is bound as associated data so a value cannot be
/// re-labelled with another key id; tampering is detected by the 128-bit tag.
/// </summary>
public sealed class AesGcmCredentialProtector : ICredentialProtector
{
    private const string FormatVersion = "v1";
    private const char Separator = ':';
    private const int FormatPartCount = 3;
    private const int KeySizeBytes = 32;
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;
    private const string AssociatedDataPrefix = "smtp-engine/credential/";

    private readonly Dictionary<string, byte[]> _keys;
    private readonly string _activeKeyId;

    public AesGcmCredentialProtector(IOptions<CredentialEncryptionOptions> options)
    {
        var value = options.Value;
        _keys = value.Keys.ToDictionary(k => k.Key, k => DecodeKey(k.Key, k.Value), StringComparer.Ordinal);
        _activeKeyId = value.ActiveKeyId;

        if (_activeKeyId.Contains(Separator, StringComparison.Ordinal) || !_keys.ContainsKey(_activeKeyId))
        {
            throw new InvalidOperationException($"Credential encryption key '{_activeKeyId}' is not configured. Set {CredentialEncryptionOptions.SectionName}:Keys:{_activeKeyId} from a secret store.");
        }
    }

    public string Protect(string plaintext)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
        var tag = new byte[TagSizeBytes];
        var cipher = new byte[plainBytes.Length];

        using (var aes = new AesGcm(_keys[_activeKeyId], TagSizeBytes))
        {
            aes.Encrypt(nonce, plainBytes, cipher, tag, AssociatedData(_activeKeyId));
        }

        CryptographicOperations.ZeroMemory(plainBytes);
        var payload = new byte[NonceSizeBytes + TagSizeBytes + cipher.Length];
        nonce.CopyTo(payload, 0);
        tag.CopyTo(payload, NonceSizeBytes);
        cipher.CopyTo(payload, NonceSizeBytes + TagSizeBytes);
        return string.Join(Separator, FormatVersion, _activeKeyId, Convert.ToBase64String(payload));
    }

    public string Unprotect(string protectedValue)
    {
        var parts = (protectedValue ?? string.Empty).Split(Separator);
        if (parts.Length != FormatPartCount || parts[0] != FormatVersion)
        {
            throw new CryptographicException("The stored credential has an unknown format.");
        }

        if (!_keys.TryGetValue(parts[1], out var key))
        {
            throw new CryptographicException($"The stored credential was encrypted with key '{parts[1]}', which is not configured.");
        }

        byte[] payload;
        try
        {
            payload = Convert.FromBase64String(parts[2]);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("The stored credential is corrupted.", ex);
        }

        if (payload.Length < NonceSizeBytes + TagSizeBytes)
        {
            throw new CryptographicException("The stored credential is corrupted.");
        }

        var nonce = payload.AsSpan(0, NonceSizeBytes);
        var tag = payload.AsSpan(NonceSizeBytes, TagSizeBytes);
        var cipher = payload.AsSpan(NonceSizeBytes + TagSizeBytes);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(key, TagSizeBytes);
        aes.Decrypt(nonce, cipher, tag, plain, AssociatedData(parts[1]));
        try
        {
            return Encoding.UTF8.GetString(plain);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>Generates a new random key (base64) – used by the setup tooling / docs.</summary>
    public static string GenerateKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(KeySizeBytes));

    private static byte[] AssociatedData(string keyId) => Encoding.UTF8.GetBytes(AssociatedDataPrefix + keyId);

    private static byte[] DecodeKey(string keyId, string base64)
    {
        byte[] key;
        try
        {
            key = Convert.FromBase64String(base64 ?? string.Empty);
        }
        catch (FormatException ex)
        {
            throw new InvalidOperationException($"Credential encryption key '{keyId}' is not valid base64.", ex);
        }

        return key.Length == KeySizeBytes
            ? key
            : throw new InvalidOperationException($"Credential encryption key '{keyId}' must be {KeySizeBytes} bytes (256 bits).");
    }
}
