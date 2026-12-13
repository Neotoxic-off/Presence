using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text.Json;
using Presence.Security;
using Serilog;

namespace Presence.Notifications;

/// <summary>
/// The VAPID key pair push services know this server by, made once and kept
/// in vapid.json in the data volume, the private key encrypted with the
/// secrets key. Only the public key ever leaves the backend.
/// </summary>
internal sealed class VapidKeys : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly ECDsa _signer;
    private readonly Lock _gate = new();

    public VapidKeys(string path, SecretCipher cipher, ILogger logger)
    {
        _signer = Load(path, cipher, logger) ?? Create(path, cipher, logger);
        PublicKey = Base64Url.EncodeToString(WebPush.PublicKeyOf(_signer));
    }

    /// <summary>The application server key a browser subscribes with, base64url.</summary>
    public string PublicKey { get; }

    public string Authorization(Uri endpoint, DateTimeOffset now)
    {
        // One key object shared by concurrent sends: its operations are not documented as thread-safe.
        lock (_gate)
        {
            return WebPush.VapidAuthorization(endpoint, _signer, now);
        }
    }

    public void Dispose() => _signer.Dispose();

    private static ECDsa? Load(string path, SecretCipher cipher, ILogger logger)
    {
        StoredVapidKeys? stored;

        try
        {
            stored = JsonSerializer.Deserialize<StoredVapidKeys>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.Error(exception, "Could not read the push keys {Path}; making new ones", path);
            return null;
        }

        byte[]? privateKey = WebPush.Decode(cipher.Unprotect(stored?.PrivateKey));
        byte[]? publicKey = WebPush.Decode(stored?.PublicKey);

        if (privateKey is not { Length: WebPush.PrivateKeyLength } || !WebPush.IsPublicKey(publicKey))
        {
            // The subscriptions are encrypted with the same secrets key: they are lost with it.
            logger.Error("The push keys {Path} cannot be used (was PRESENCE_SECRETS_KEY changed?); making new ones", path);
            return null;
        }

        try
        {
            return ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                D = privateKey,
                Q = WebPush.PointOf(publicKey),
            });
        }
        catch (Exception exception) when (exception is CryptographicException or PlatformNotSupportedException)
        {
            logger.Error(exception, "The push keys {Path} do not form a key pair; making new ones", path);
            return null;
        }
    }

    private static ECDsa Create(string path, SecretCipher cipher, ILogger logger)
    {
        var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] privateKey = signer.ExportParameters(includePrivateParameters: true).D
            ?? throw new CryptographicException("the new push key has no private part");
        StoredVapidKeys stored = new(
            Base64Url.EncodeToString(WebPush.PublicKeyOf(signer)),
            cipher.Protect(Base64Url.EncodeToString(privateKey)));

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".");
            AtomicFile.Write(path, JsonSerializer.SerializeToUtf8Bytes(stored, JsonOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.Error(exception, "Could not write the push keys {Path}: phones must turn notifications on again after a restart", path);
        }

        return signer;
    }

    private sealed record StoredVapidKeys(string? PublicKey, string? PrivateKey);
}
