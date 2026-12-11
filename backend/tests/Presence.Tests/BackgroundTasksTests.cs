using System.Globalization;
using Serilog.Events;
using Xunit;

namespace Presence.Tests;

/// <summary>A task nobody awaits still reports its failure.</summary>
public sealed class BackgroundTasksTests
{
    [Fact]
    public async Task LogFailure_OfAFailedTask_LogsTheErrorWithItsException()
    {
        LogCapture log = new();

        Task.FromException(new InvalidOperationException("boom")).LogFailure(log.Logger, "Background work failed");

        LogEvent logged = await log.FirstError.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Background work failed", logged.RenderMessage(CultureInfo.InvariantCulture));
        Assert.Equal("boom", logged.Exception?.InnerException?.Message);
    }

    [Fact]
    public void LogFailure_OfACompletedTask_LogsNothing()
    {
        LogCapture log = new();

        Task.CompletedTask.LogFailure(log.Logger, "Background work failed");

        Assert.Empty(log.Messages(LogEventLevel.Error));
    }
}
