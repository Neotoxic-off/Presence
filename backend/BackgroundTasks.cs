namespace Presence;

internal static class BackgroundTasks
{
    /// <summary>
    /// Logs the failure of a task nobody awaits, so its exception is observed and
    /// seen instead of vanishing with the task.
    /// </summary>
    public static void LogFailure(this Task task, ILogger logger, string message) =>
        _ = task.ContinueWith(
            failed => logger.Error(failed.Exception, message),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
}
