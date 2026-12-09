using System.Text.Json;
using Windows.Media.Control;

if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
    Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/qa/real-playback-endpoint-20261209") return 90;
var m=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
var records=new List<object>();
foreach(var s in m.GetSessions().Where(x=>x.SourceAppUserModelId.Contains("Chrome",StringComparison.OrdinalIgnoreCase)))
{
    var raw=await s.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
    var t=s.GetTimelineProperties();
    if(raw is null || raw.Title is not ("MelosQA-Tone-Alpha" or "MelosQA-Tone-Beta")) continue;
    records.Add(new { title=raw.Title, status=s.GetPlaybackInfo().PlaybackStatus.ToString(), nativePosition=(t.Position-t.StartTime).TotalSeconds,
        length=(t.EndTime-t.StartTime).TotalSeconds, t.LastUpdatedTime });
}
Console.WriteLine(JsonSerializer.Serialize(records));
return 0;
