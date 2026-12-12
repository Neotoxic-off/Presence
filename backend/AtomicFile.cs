namespace Presence;

internal static class AtomicFile
{
    /// <summary>
    /// Writes <paramref name="content"/> to a temporary file next to <paramref name="path"/>,
    /// then moves it into place, so a reader sees the previous file or the whole new one,
    /// never a partial write. The write is not cancellable: an aborted request must not
    /// leave half a file behind. On failure the temporary file is deleted and the
    /// exception propagates.
    /// </summary>
    public static async Task WriteAsync(string path, Stream content)
    {
        string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";

        try
        {
            FileStream file = new(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await using (file.ConfigureAwait(false))
            {
                await content.CopyToAsync(file, CancellationToken.None).ConfigureAwait(false);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporaryPath);
            throw;
        }
    }

    /// <summary>The synchronous <see cref="WriteAsync"/>, for small files written under a lock.</summary>
    public static void Write(string path, byte[] content)
    {
        string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";

        try
        {
            File.WriteAllBytes(temporaryPath, content);
            File.Move(temporaryPath, path, overwrite: true);
        }
        catch
        {
            File.Delete(temporaryPath);
            throw;
        }
    }
}
