using System.IO;
using System.Text.Json;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services;

// Account credentials live outside settings exports and user-default snapshots.
internal sealed record SpotifyConnection(string ClientId, string ProtectedRefreshToken, string? DeviceId, string? Scope = null)
{
    public override string ToString() => nameof(SpotifyConnection);

    internal bool HasLibraryScopes => Scope?.Split(' ') is { } scopes &&
        scopes.Contains("user-library-read") && scopes.Contains("user-library-modify");
}

/// <summary>凭据文件或其祖先目录包含重解析点/目录联接时抛出的安全异常。 / Security exception thrown when the credential file or an ancestor directory contains a reparse point or junction.</summary>
internal sealed class SpotifyRedirectedPathException(string message) : IOException(message);

internal sealed class SpotifyConnectionStore(string path)
{
    internal static string DefaultPath => Path.Combine(
        SettingsPersistenceService.ResolveDefaultDataDirectory(), "spotify.json");

    private const int MaximumBytes = 64 * 1024;

    private void CheckPath()
    {
        // Do not follow a redirected credential file or directory. Missing parts
        // are allowed so the first connection can create its storage directory.
        string full = Path.GetFullPath(path);
        int start = Path.GetPathRoot(full)!.Length;
        while (true)
        {
            int separator = full.IndexOf(Path.DirectorySeparatorChar, start);
            var entry = separator < 0 ? full : full[..separator];
            try
            {
                if ((File.GetAttributes(entry) & FileAttributes.ReparsePoint) != 0)
                    throw new SpotifyRedirectedPathException("Refusing a redirected Spotify connection path.");
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            if (separator < 0) return;
            start = separator + 1;
        }
    }

    internal SpotifyConnection? Load()
    {
        try
        {
            CheckPath();
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length is <= 0 or > MaximumBytes) return null;
            var connection = JsonSerializer.Deserialize<SpotifyConnection>(file);
            return connection is not null && SpotifyAuthorization.IsClientId(connection.ClientId)
                && connection.ProtectedRefreshToken?.StartsWith(WindowsDataProtector.Prefix, StringComparison.Ordinal) == true
                && WindowsDataProtector.Unprotect(connection.ProtectedRefreshToken) is { Length: > 0 }
                ? connection : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            if (e is not (FileNotFoundException or DirectoryNotFoundException or OperationCanceledException))
                ServiceFailureLog.Report("Spotify", e);
            return null;
        }
    }

    internal void Save(SpotifyConnection? connection)
    {
        CheckPath();
        if (connection is null)
        {
            for (int attempt = 0; ; ++attempt)
            {
                CheckPath();
                try { File.Delete(path); return; }
                catch (DirectoryNotFoundException) { return; }
                catch (Exception error) when (attempt < 2 && error is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(25 * (attempt + 1));
                }
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(file, connection);
                if (file.Length > MaximumBytes) throw new IOException("Spotify connection data is too large.");
                file.Flush(flushToDisk: true);
            }
            for (int attempt = 0; ; ++attempt)
            {
                CheckPath();
                try { File.Move(temporary, path, overwrite: true); break; }
                catch (Exception error) when (attempt < 2 && error is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(25 * (attempt + 1));
                }
            }
        }
        finally { File.Delete(temporary); }
    }
}
