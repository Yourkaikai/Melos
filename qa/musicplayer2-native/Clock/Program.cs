using System.Diagnostics;
using System.Text.Json;
using Windows.Media.Control;

// Separate stock Windows session readback; no Melos assemblies/property access.
if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
    Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/heads/qa/musicplayer2-native-v142-20261209" ||
    args.Length != 3 || !int.TryParse(args[0], out var pid) || args[2] is not ("state" or "play" or "pause" or "next" or "previous"))
    return 2;
using var owner = Process.GetProcessById(pid);
var executable = owner.MainModule?.FileName;
if (!string.Equals(executable, args[1], StringComparison.OrdinalIgnoreCase) ||
    !string.Equals(Path.GetFileName(executable), "MusicPlayer2.exe", StringComparison.OrdinalIgnoreCase) ||
    owner.SessionId != Process.GetCurrentProcess().SessionId)
    return 3;

try
{
    var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
    // The original stock SMTC identity in both earlier machines was exactly MusicPlayer2.exe.
    var sessions = manager.GetSessions().Where(s =>
        string.Equals(s.SourceAppUserModelId, "MusicPlayer2.exe", StringComparison.OrdinalIgnoreCase)).ToArray();
    if (sessions.Length != 1) { Write(new { count = sessions.Length, sample = (object?)null, note = "No unique official MusicPlayer2.exe session" }); return 0; }
    var target = sessions[0];
    var sample = await State();
    if (sample is null || args[2] == "state") { Write(new { count=1, sample }); return 0; }
    var operation = args[2] switch
    {
        "play" when sample.CanPlay => target.TryPlayAsync(),
        "pause" when sample.CanPause => target.TryPauseAsync(),
        "next" when sample.CanNext => target.TrySkipNextAsync(),
        "previous" when sample.CanPrevious => target.TrySkipPreviousAsync(),
        _ => null,
    };
    bool? accepted = operation is null ? null : await operation.AsTask().WaitAsync(TimeSpan.FromSeconds(3));
    Write(new { count=1, command=args[2], accepted, sample, after = await State(), note="Acknowledgement alone is never evidence." });
    return 0;

    async Task<MusicPlayer2Sample?> State()
    {
        var media = await target.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        string? song = media?.Title switch
        {
            "MelosQA-Tone-Alpha" or "MelosQA-Tone-Alpha.wav" => "MelosQA-Tone-Alpha",
            "MelosQA-Tone-Beta" or "MelosQA-Tone-Beta.wav" => "MelosQA-Tone-Beta",
            _ => null
        };
        if (song is null) return null;
        var p = target.GetPlaybackInfo();
        var t = target.GetTimelineProperties();
        return new(song, p.PlaybackStatus.ToString(), (t.Position - t.StartTime).TotalSeconds,
            (t.EndTime - t.StartTime).TotalSeconds, t.LastUpdatedTime, p.Controls.IsPlayEnabled,
            p.Controls.IsPauseEnabled, p.Controls.IsNextEnabled, p.Controls.IsPreviousEnabled);
    }
}
catch (Exception e) { Write(new { error=e.GetType().Name, hresult=$"0x{e.HResult:X8}", sample=(object?)null, note=e.Message }); return 0; }
static void Write(object result) => Console.WriteLine(JsonSerializer.Serialize(result));
record MusicPlayer2Sample(string Song, string State, double RawPosition, double Duration, DateTimeOffset TimelineUpdatedAt,
    bool CanPlay, bool CanPause, bool CanNext, bool CanPrevious);
