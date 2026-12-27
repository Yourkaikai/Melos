using System.IO;
using AFMediaBar.Classes.Services.Lyrics;

namespace AFMediaBar.Classes.Services;

internal static class PlayerLocalFile
{
    internal static bool SafeDatabase(string path)
    {
        if (!MusicBeeCurrentFile.IsSafeLocalFile(path)) return false;
        foreach (var suffix in new[] { "-wal", "-shm", "-journal" })
            if (File.Exists(path + suffix) && !MusicBeeCurrentFile.IsSafeLocalFile(path + suffix)) return false;
        return true;
    }

    internal static FileStream Open(string path, long limit = 4 * 1024 * 1024)
    {
        if (!MusicBeeCurrentFile.IsSafeLocalFile(path)) throw new IOException("Not a regular local file");
        var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            if (stream.Length > limit) throw new IOException("Player state exceeds the read limit");
            return stream;
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }
}
