using System.Diagnostics;
using System.Text.Json;
using Windows.Media.Control;

if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
    args.Length != 2 || !int.TryParse(args[0], out var pid)) return 2;
try
{
    using var owner = Process.GetProcessById(pid);
    var actualExe = owner.MainModule?.FileName;
    if (!string.Equals(actualExe, args[1], StringComparison.OrdinalIgnoreCase) ||
        !string.Equals(Path.GetFileName(actualExe), "QQMusic.exe", StringComparison.OrdinalIgnoreCase)) return 3;
    var m = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    var allMatches = m.GetSessions().Where(s =>
        string.Equals(s.SourceAppUserModelId, "QQMusic.exe", StringComparison.OrdinalIgnoreCase)).ToArray();
    if (allMatches.Length != 1) { Print(new { attempted = false, note = "No unique QQMusic.exe Windows session", count = allMatches.Length }); return 0; }
    var s = allMatches[0];
    async Task<QqSample?> Read()
    {
        var media = await s.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        if (media is null || media.Title is not ("MelosQA-Tone-Alpha" or "MelosQA-Tone-Beta" or
            "MelosQA-Tone-Alpha.wav" or "MelosQA-Tone-Beta.wav")) return null;
        var state = s.GetPlaybackInfo();
        var timeline = s.GetTimelineProperties();
        return new(media.Title, state.PlaybackStatus.ToString(),
            (timeline.Position - timeline.StartTime).TotalSeconds, (timeline.EndTime - timeline.StartTime).TotalSeconds,
            state.Controls.IsPlayEnabled);
    }
    var before = await Read();
    if (before is null || before.State == "Playing" || !before.CanPlay)
    {
        Print(new { attempted = false, before, note = "Needs the exact loaded synthetic track, not already playing, with Play advertised" });
        return 0;
    }
    bool accepted = await s.TryPlayAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
    var clock=Stopwatch.StartNew();
    var samples = new List<QqSample>();
    while (clock.ElapsedMilliseconds < 5200)
    {
        if (owner.HasExited) break;
        var sample = await Read();
        if (sample is not null && sample.Song == before.Song) samples.Add(sample);
        await Task.Delay(230);
    }
    bool becamePlaying = samples.Any(x => x.State == "Playing");
    bool progressed = samples.Any(x => x.State == "Playing" && x.Position >= before.Position + 0.35);
    Print(new { attempted = true, accepted, before, becamePlaying, progressed, samples,
        note = "Windows native command acknowledgement is not independent evidence of real playback; check actual same-track state/position." });
    return 0;
}
catch(Exception e) { Print(new { attempted = false, exceptionType = e.GetType().FullName, hresult = e.HResult, reason = e.Message }); return 0; }
static void Print(object result) => Console.WriteLine(JsonSerializer.Serialize(result));
record QqSample(string Song, string State, double Position, double Duration, bool CanPlay);
