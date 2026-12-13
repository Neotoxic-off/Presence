using System.Text.Json;

namespace Presence.Setup;

/// <summary>Where the first-run setup stands; a null date means that part is still to do.</summary>
internal sealed record SetupState(DateTimeOffset? DisclaimerAcceptedAt, DateTimeOffset? CompletedAt)
{
    public static readonly SetupState Fresh = new(null, null);
}

internal enum SetupChange
{
    Done,
    DisclaimerMissing,
    NotSaved,
}

/// <summary>
/// The first-run setup, in setup.json in the data volume: when the disclaimer
/// was accepted and when the wizard was completed. Each date is set once and
/// then kept, so a repeated call changes nothing.
/// </summary>
internal sealed class SetupStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _path;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private SetupState _state = SetupState.Fresh;

    public SetupStore(string path, TimeProvider clock, ILogger logger)
    {
        _path = path;
        _clock = clock;
        _logger = logger;
        Load();
    }

    public SetupState Get()
    {
        lock (_gate)
        {
            return _state;
        }
    }

    /// <summary>
    /// Records the disclaimer. <paramref name="complete"/> also closes the setup:
    /// an instance that already runs accounts only owes the disclaimer.
    /// </summary>
    public SetupChange AcceptDisclaimer(bool complete)
    {
        lock (_gate)
        {
            DateTimeOffset now = _clock.GetUtcNow();
            DateTimeOffset? completedAt = complete ? _state.CompletedAt ?? now : _state.CompletedAt;
            return Save(new SetupState(_state.DisclaimerAcceptedAt ?? now, completedAt));
        }
    }

    /// <summary>Closes the setup; refused until the disclaimer is accepted.</summary>
    public SetupChange Complete()
    {
        lock (_gate)
        {
            return _state.DisclaimerAcceptedAt is null
                ? SetupChange.DisclaimerMissing
                : Save(_state with { CompletedAt = _state.CompletedAt ?? _clock.GetUtcNow() });
        }
    }

    /// <summary>Re-reads the file after a restore replaced it.</summary>
    public void Reload()
    {
        lock (_gate)
        {
            Load();
        }
    }

    private SetupChange Save(SetupState next)
    {
        if (next == _state)
        {
            return SetupChange.Done;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path)) ?? ".");
            AtomicFile.Write(_path, JsonSerializer.SerializeToUtf8Bytes(next, JsonOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(exception, "Could not write the setup state {Path}", _path);
            return SetupChange.NotSaved;
        }

        _state = next;
        return SetupChange.Done;
    }

    private void Load()
    {
        try
        {
            _state = JsonSerializer.Deserialize<SetupState>(File.ReadAllText(_path), JsonOptions) ?? SetupState.Fresh;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            _state = SetupState.Fresh;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.Warning(exception, "Could not read the setup state {Path}; the setup starts over", _path);
            _state = SetupState.Fresh;
        }
    }
}
