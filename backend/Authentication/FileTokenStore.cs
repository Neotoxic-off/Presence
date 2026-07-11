using Serilog;

namespace Presence.Authentication;

public sealed class FileTokenStore : ITokenStore
{
    private readonly string _path;
    private readonly ILogger _logger;

    public FileTokenStore(string path, ILogger logger)
    {
        _path = path;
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

            _logger.Debug("Refresh token loaded from {Path}", _path);
            return File.ReadAllText(_path).Trim();
        }
        catch (Exception exception)
        {
            _logger.Warning(exception, "Could not read token file {Path}", _path);
            return null;
        }
    }

    public void Save(string token)
    {
        try
        {
            string? directory = Path.GetDirectoryName(_path);

            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.WriteAllText(_path, token);
            _logger.Information("Refresh token stored at {Path}", _path);
        }
        catch (Exception exception)
        {
            _logger.Warning(exception, "Could not persist token, login will be required on next run");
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
        catch (Exception exception)
        {
            _logger.Warning(exception, "Could not delete token file {Path}", _path);
        }
    }
}
