using System.Security.Cryptography;
using System.Text;

namespace ShipRight.Modules.Ai;

/// <summary>
/// What a ciphertext is bound to. Changing any field makes the ciphertext undecryptable, so a row copied to another
/// company, scope or provider cannot be read there.
/// </summary>
public sealed record SecretContext(
    string RowId,
    string CompanyId,
    string Scope,
    string ScopeId,
    string Provider,
    string KeyId = SecretProtector.CurrentKeyId);

public sealed record EncryptedSecret(byte[] Ciphertext, byte[] Nonce, string KeyId);

/// <summary>
/// AES-256-GCM for secrets at rest. The key-encryption key comes from the environment (or a secret store) and is
/// never in the database; each company gets its own derived data key, so a dump plus a leaked row from one company
/// says nothing about another. The KEK must not be stored beside the database backup.
/// </summary>
public sealed class SecretProtector
{
    public const string SettingName = "SHIPRIGHT__SECRETS__KEY";
    public const string CurrentKeyId = "v1";
    private const int NonceBytes = 12;
    private const int TagBytes = 16;

    private readonly byte[] _kek;

    public SecretProtector(byte[] kek)
    {
        if (kek.Length != 32) throw new ArgumentException("The secret key must be 32 bytes (base64 of 32 bytes).", nameof(kek));
        _kek = kek;
    }

    public static SecretProtector FromEnvironment() => new(ParseKey(Environment.GetEnvironmentVariable(SettingName)));

    public static byte[] ParseKey(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException(
                $"{SettingName} is not set. Generate one with: openssl rand -base64 32 (or any 32-byte base64 value).");

        try
        {
            var bytes = Convert.FromBase64String(value.Trim());
            if (bytes.Length == 32) return bytes;
        }
        catch (FormatException)
        {
            // fall through to the message below
        }

        throw new InvalidOperationException($"{SettingName} must be base64 of exactly 32 bytes.");
    }

    public EncryptedSecret Protect(string plaintext, SecretContext context)
    {
        if (plaintext.Length == 0) throw new ArgumentException("There is nothing to protect.", nameof(plaintext));

        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plain.Length];
        var tag = new byte[TagBytes];

        using var aes = new AesGcm(DataKey(context.CompanyId, context.KeyId), TagBytes);
        aes.Encrypt(nonce, plain, cipher, tag, Aad(context));

        CryptographicOperations.ZeroMemory(plain);
        return new EncryptedSecret([.. cipher, .. tag], nonce, context.KeyId);
    }

    public string Unprotect(EncryptedSecret secret, SecretContext context)
    {
        if (secret.KeyId != context.KeyId) context = context with { KeyId = secret.KeyId };
        if (secret.Ciphertext.Length <= TagBytes) throw new CryptographicException("The secret is damaged.");

        var cipher = secret.Ciphertext.AsSpan(0, secret.Ciphertext.Length - TagBytes).ToArray();
        var tag = secret.Ciphertext.AsSpan(secret.Ciphertext.Length - TagBytes).ToArray();
        var plain = new byte[cipher.Length];

        using var aes = new AesGcm(DataKey(context.CompanyId, secret.KeyId), TagBytes);
        try
        {
            aes.Decrypt(secret.Nonce, cipher, tag, plain, Aad(context));
            return Encoding.UTF8.GetString(plain);
        }
        catch (CryptographicException)
        {
            throw new CryptographicException("The secret could not be read with this key.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    private byte[] DataKey(string companyId, string keyId) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, _kek, 32,
            salt: Encoding.UTF8.GetBytes(companyId), info: Encoding.UTF8.GetBytes($"shipright/ai-key/{keyId}"));

    private static byte[] Aad(SecretContext context) =>
        Encoding.UTF8.GetBytes(string.Join('\u001f',
            context.RowId, context.CompanyId, context.Scope, context.ScopeId, context.Provider, context.KeyId));
}
