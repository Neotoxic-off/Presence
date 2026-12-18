using System.Text;
using Presence.Security;
using Serilog;

namespace Presence.Authentication;

internal sealed class FileTokenStore : ITokenStore
{
    private readonly string _path;
    private readonly SecretCipher _cipher;
    private readonly ILogger _logger;

    public FileTokenStore(string path, SecretCipher cipher, ILogger logger)
    {
        _path = path;
        _cipher = cipher;
        _logger = logger;
    }

    public string? Load()
    {
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            string stored = File.ReadAllText(_path).Trim();

            // Transparent migration of tokens written before encryption was enabled.
            if (_cipher.CanEncrypt && !SecretCipher.IsProtected(stored))
            {
                Save(stored);
            }

            _logger.Debug("Refresh token loaded from {Path}", _path);
            return _cipher.Unprotect(stored);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(exception, "Could not read token file {Path}", _path);
            return null;
        }
    }

    public bool Save(string token)
    {
        try
        {
            string? directory = Path.GetDirectoryName(_path);

            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            AtomicFile.Write(_path, Encoding.UTF8.GetBytes(_cipher.Protect(token)));
            _logger.Information("Refresh token stored at {Path}", _path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(exception, "Could not persist token, login will be required on next run");
            return false;
        }
    }

    public void Delete()
    {
        try
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
                _logger.Information("Stored refresh token deleted");
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(exception, "Could not delete token file {Path}", _path);
        }
    }
}
