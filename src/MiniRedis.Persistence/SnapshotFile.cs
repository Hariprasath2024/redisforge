namespace MiniRedis.Persistence;

/// <summary>Writes and reads the snapshot file so that a crash at any moment never destroys the last good snapshot.</summary>
/// <remarks>
/// <para><b>The write sequence</b> and what a crash at each step leaves behind:</para>
/// <code>
/// 1. write all bytes to  dump.mrdb.tmp     crash → old dump.mrdb intact; a partial .tmp is ignored and overwritten next time
/// 2. fsync dump.mrdb.tmp                   crash → same
/// 3. rename .tmp → dump.mrdb (atomic)      crash → either the old file or the complete new one, never a mix
/// </code>
/// <para>
/// <b>Why step 2 matters.</b> <c>Write</c> only copies bytes into the OS page cache, and the OS writes them to disk
/// later, in any order. Without the fsync, the OS could persist the rename (a small metadata change) before the
/// data. After a power cut, <c>dump.mrdb</c> would then exist with garbage or zeros inside. This really happened
/// to ext4 users in 2009, and it is why <c>Flush(flushToDisk: true)</c> comes before the rename.
/// </para>
/// <para>
/// <b>Known gap.</b> On Linux, the rename itself is only durable after an fsync of the <i>directory</i>. .NET has no
/// portable API for that. After a power cut, the system may come back with the previous snapshot, which is still a
/// valid snapshot, just an older one. A crash never leaves a corrupt one.
/// </para>
/// </remarks>
public static class SnapshotFile
{
    public static string TempPathFor(string path) => path + ".tmp";

    /// <summary>Atomically replaces <paramref name="path"/> with <paramref name="content"/>, durably.</summary>
    public static Task WriteAtomicallyAsync(string path, SegmentedMemoryStream content, CancellationToken cancellationToken) =>
        WriteAtomicallyAsync(path, content, OpenForWrite, cancellationToken);

    /// <summary>Test seam: lets a test supply a stream that fails halfway, to simulate a crash during the write.</summary>
    internal static async Task WriteAtomicallyAsync(
        string path,
        SegmentedMemoryStream content,
        Func<string, Stream> openForWrite,
        CancellationToken cancellationToken)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);

        string tempPath = TempPathFor(path);
        try
        {
            await using (Stream file = openForWrite(tempPath))
            {
                await content.CopyContentToAsync(file, cancellationToken);

                // fsync. There is no async version: it blocks this (background) thread until the disk confirms.
                if (file is FileStream fileStream)
                {
                    fileStream.Flush(flushToDisk: true);
                }
                else
                {
                    file.Flush();
                }
            }

            // On the same volume this is an atomic rename (rename(2) on Linux, MoveFileEx on Windows).
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            TryDelete(tempPath); // the target file was never touched
            throw;
        }
    }

    /// <summary>Reads and validates the snapshot, or returns <c>null</c> if there is no snapshot file yet.</summary>
    /// <exception cref="SnapshotCorruptedException">The file exists but is damaged.</exception>
    public static Snapshot? TryRead(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 64 * 1024);
        return SnapshotReader.Read(file);
    }

    private static Stream OpenForWrite(string path) =>
        // FileMode.Create truncates a leftover .tmp from an earlier crash. FileShare.None: nobody reads it half-written.
        new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 64 * 1024, useAsync: true);

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort: a leftover .tmp is harmless and overwritten by the next save.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
