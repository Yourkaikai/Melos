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
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AFMediaBar", "spotify.json");

    internal SpotifyConnection? Load()
    {
        try
        {
            var connection = JsonSerializer.Deserialize<SpotifyConnection>(File.ReadAllText(path));
            return connection is not null && SpotifyAuthorization.IsClientId(connection.ClientId)
                && connection.ProtectedRefreshToken?.StartsWith(WindowsDataProtector.Prefix, StringComparison.Ordinal) == true
                ? connection : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal void Save(SpotifyConnection? connection)
    {
        if (connection is null)
        {
            if (File.Exists(path)) File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(connection));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
