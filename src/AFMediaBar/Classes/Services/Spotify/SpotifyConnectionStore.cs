using System.IO;
using System.Text.Json;
using AFMediaBar.Classes.Utils;

namespace AFMediaBar.Classes.Services;

// Account credentials live outside settings exports and user-default snapshots.
internal sealed record SpotifyConnection(string ClientId, string ProtectedRefreshToken, string? DeviceId, string? Scope = null)
{
    internal bool HasLibraryScopes => Scope?.Split(' ') is { } scopes &&
        scopes.Contains("user-library-read") && scopes.Contains("user-library-modify");
}

internal sealed class SpotifyConnectionStore(string path)
{
    internal static string DefaultPath => Path.Combine(
        SettingsPersistenceService.ResolveDefaultDataDirectory(), "spotify.json");

    internal SpotifyConnection? Load()
    {
        try
        {
            var connection = JsonSerializer.Deserialize<SpotifyConnection>(File.ReadAllText(path));
            return connection is not null && SpotifyAuthorization.IsClientId(connection.ClientId)
                && connection.ProtectedRefreshToken?.StartsWith(WindowsDataProtector.Prefix, StringComparison.Ordinal) == true
                ? connection : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            if (e is not (FileNotFoundException or DirectoryNotFoundException or OperationCanceledException))
                ServiceFailureLog.Report("Spotify", e);
            return null;
        }
    }

    internal void Save(SpotifyConnection? connection)
    {
        if (connection is null)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                JsonSerializer.Serialize(file, connection);
                file.Flush(flushToDisk: true);
            }
            for (int attempt = 0; ; ++attempt)
            {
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
