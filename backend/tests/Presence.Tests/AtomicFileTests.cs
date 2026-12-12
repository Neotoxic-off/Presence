using Xunit;

namespace Presence.Tests;

/// <summary>Cache files are replaced whole: a reader sees the old file or the new one, never a part.</summary>
public sealed class AtomicFileTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("presence-atomic-").FullName;

    private string FinalPath => Path.Combine(_directory, "image.jpg");

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task WriteAsync_WritesTheWholeContent()
    {
        await AtomicFile.WriteAsync(FinalPath, new MemoryStream([1, 2, 3]));

        Assert.Equal([1, 2, 3], await File.ReadAllBytesAsync(FinalPath));
    }

    [Fact]
    public async Task WriteAsync_ReplacesAnExistingFile()
    {
        await File.WriteAllBytesAsync(FinalPath, [9, 9, 9, 9]);

        await AtomicFile.WriteAsync(FinalPath, new MemoryStream([1]));

        Assert.Equal([1], await File.ReadAllBytesAsync(FinalPath));
    }

    [Fact]
    public async Task WriteAsync_FailingPartWay_LeavesNoFileAtTheFinalPath()
    {
        await Assert.ThrowsAsync<IOException>(
            () => AtomicFile.WriteAsync(FinalPath, new FailingAfterOneChunkStream()));

        Assert.False(File.Exists(FinalPath));
        Assert.Empty(Directory.GetFiles(_directory));
    }

    [Fact]
    public async Task WriteAsync_FailingPartWay_KeepsThePreviousFileWhole()
    {
        await File.WriteAllBytesAsync(FinalPath, [9, 9, 9, 9]);

        await Assert.ThrowsAsync<IOException>(
            () => AtomicFile.WriteAsync(FinalPath, new FailingAfterOneChunkStream()));

        Assert.Equal([9, 9, 9, 9], await File.ReadAllBytesAsync(FinalPath));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void Write_ReplacesAnExistingFileAndLeavesNoTemporaryFile()
    {
        File.WriteAllBytes(FinalPath, [9, 9, 9, 9]);

        AtomicFile.Write(FinalPath, [1, 2]);

        Assert.Equal([1, 2], File.ReadAllBytes(FinalPath));
        Assert.Single(Directory.GetFiles(_directory));
    }

    [Fact]
    public void Write_IntoAMissingFolder_ThrowsAndLeavesNothing()
    {
        string path = Path.Combine(_directory, "missing", "file.json");

        Assert.Throws<DirectoryNotFoundException>(() => AtomicFile.Write(path, [1]));
        Assert.Empty(Directory.GetFileSystemEntries(_directory));
    }

    /// <summary>Hands out one chunk of bytes, then fails like a dropped connection.</summary>
    private sealed class FailingAfterOneChunkStream : Stream
    {
        private bool _served;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_served)
            {
                throw new IOException("connection dropped");
            }

            _served = true;
            Array.Fill(buffer, (byte)7, offset, count);
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_served)
            {
                throw new IOException("connection dropped");
            }

            _served = true;
            buffer.Span.Fill(7);
            return ValueTask.FromResult(buffer.Length);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
