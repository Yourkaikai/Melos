using System;
using System.Collections.Generic;
using System.IO;

namespace AFMediaBar.Classes.Services;

/// <summary>主程序和轻量监听器共用的启动约定。 / Shared launch contract for Melos and the player listener.</summary>
internal static class PlayerLink
{
    internal const string FileName = "Melos.PlayerLink.exe";
    internal const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string ValueName = "AFMediaBar";
    internal const string StopEvent = @"Local\Melos.PlayerLink.Stop";
    internal const string WaitArgument = "--wait";
    internal const string OnExitArgument = "--after-exit";

    // Only dedicated desktop players. Do not wake on browser tabs, URL handlers or service processes.
    internal static readonly IReadOnlyDictionary<string, string[]> Players = new Dictionary<string, string[]>
    {
        ["netease"] = ["cloudmusic"],
        ["qqmusic"] = ["QQMusic"],
        ["kugou"] = ["KuGou", "KuGouMusic", "kgmusic", "KuGouConcept"],
        ["kuwo"] = ["KwMusic"],
        ["sodamusic"] = ["SodaMusic"],
        ["spotify"] = ["Spotify"],
        ["applemusic"] = ["AppleMusic"],
        ["saltplayer"] = ["SaltPlayer", "SaltPlayerDesktop"],
        ["bodian"] = ["bodian_pc"],
        ["lxmusic"] = ["lx-music-desktop"],
        ["anylisten"] = ["any-listen", "AnyListen"],
        ["aimp"] = ["AIMP", "AIMP2", "AIMP3", "AIMP4", "AIMP5", "AIMP64"],
        ["foobar2000"] = ["foobar2000"],
        ["musicbee"] = ["MusicBee"],
        ["musicplayer2"] = ["MusicPlayer2"],
        ["youtubemusic"] = ["YouTube Music", "ytmdesktop", "pear-desktop"],
        ["moekoemusic"] = ["MoeKoe Music", "MoeKoeMusic"],
        ["neriplayer"] = ["neri-player-desktop", "NeriPlayer"],
        ["huaweimusic"] = ["HuaweiMusic", "HUAWEI Music"],
        ["itunes"] = ["iTunes"],
        ["myplayergo"] = ["MyPlayerGO"],
        ["tidal"] = ["TIDAL"],
        ["qobuz"] = ["Qobuz"],
        ["deezer"] = ["Deezer"],
        ["cider"] = ["Cider"],
        ["yesplaymusic"] = ["YesPlayMusic"]
    };

    internal static string ListenerFor(string executable) =>
        Path.Combine(Path.GetDirectoryName(executable) ?? string.Empty, FileName);

    internal static string Command(string executable, string player)
    {
        if (!Players.ContainsKey(player)) throw new ArgumentException(nameof(player));
        return $"\"{ListenerFor(executable)}\" {WaitArgument} {player}";
    }

    internal static string ReadPlayer(string? command, string executable)
    {
        if (string.IsNullOrWhiteSpace(command)) return string.Empty;
        int separator = command!.LastIndexOf(' ');
        if (separator <= 0) return string.Empty;
        string id = command.Substring(separator + 1);
        return Players.ContainsKey(id) && string.Equals(command, Command(executable, id), StringComparison.OrdinalIgnoreCase)
            ? id : string.Empty;
    }
}

/// <summary>只在目标播放器新开时启动。 / Distinguish a new player from the instance left open at manual exit.</summary>
internal sealed class PlayerLaunchGate
{
    private readonly HashSet<int> _existing;
    private bool _started;

    internal PlayerLaunchGate(IEnumerable<int> existing) => _existing = new HashSet<int>(existing);

    internal bool Observe(ICollection<int>? running)
    {
        if (_started || running is null) return false;
        _existing.IntersectWith(running);
        if (_existing.Count > 0 || running.Count == 0) return false;
        _started = true;
        return true;
    }
}
