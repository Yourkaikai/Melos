using System.Diagnostics;
using System.Text.Json;
using Windows.Media.Control;
using Windows.Media.Ocr;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Storage;

if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
    Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/heads/qa/melos-kugou-kuwo-native-20261209")
    return 2;
if (args.Length==2 && args[0]=="ocr")
{
    try
    {
        var root=Path.GetFullPath(Environment.GetEnvironmentVariable("RUNNER_TEMP")!);
        var file=Path.GetFullPath(args[1]);
        if (!file.StartsWith(root + Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) ||
            !file.EndsWith(".png",StringComparison.OrdinalIgnoreCase)) return 2;
        var engine=OcrEngine.TryCreateFromLanguage(new Language("en-US"));
        if (engine is null) { Output(new { error="Windows en-US OCR unavailable" }); return 0; }
        var storage=await StorageFile.GetFileFromPathAsync(file).AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        using var stream=await storage.OpenReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        var decoder=await BitmapDecoder.CreateAsync(stream).AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        using var bitmap=await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied).AsTask().WaitAsync(TimeSpan.FromSeconds(2));
        var ocr=await engine.RecognizeAsync(bitmap).AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        var lines=ocr.Lines.Select(line=>new { line.Text, words=line.Words.Select(w=>new { w.Text,w.BoundingRect.X,w.BoundingRect.Y,w.BoundingRect.Width,w.BoundingRect.Height }).ToArray() }).ToArray();
        Output(new { lines }); return 0;
    }
    catch(Exception e){ Output(new { error=e.GetType().Name,hresult=$"0x{e.HResult:X8}",e.Message }); return 0; }
}
if (args.Length!=4 || args[0]!="state" || !int.TryParse(args[2],out var pid) || args[1] is not ("kugou" or "kuwo"))
    return 2;
try
{
    using var owner=Process.GetProcessById(pid);
    var executable=owner.MainModule?.FileName;
    var name=Path.GetFileName(executable);
    string[] allowed=args[1]=="kugou" ? ["KuGou.exe","KuGouMusic.exe","KGMusic.exe"] : ["KwMusic.exe"];
    if(!string.Equals(executable,args[3],StringComparison.OrdinalIgnoreCase) ||
       !allowed.Contains(name,StringComparer.OrdinalIgnoreCase) ||
       owner.SessionId != Process.GetCurrentProcess().SessionId) return 3;
    var manager=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(4));
    var all=manager.GetSessions();
    var exact=all.Where(x=>string.Equals(x.SourceAppUserModelId,name,StringComparison.OrdinalIgnoreCase) ||
                           string.Equals(x.SourceAppUserModelId,executable,StringComparison.OrdinalIgnoreCase)).ToArray();
    string[] visibleIds=all.Select(s=>s.SourceAppUserModelId).ToArray();
    if (exact.Length!=1) {Output(new { exact=exact.Length,visibleIds,sample=(object?)null }); return 0; }
    var s=exact[0];
    var m=await s.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
    var t=s.GetTimelineProperties();
    var p=s.GetPlaybackInfo();
    Output(new {exact=1,visibleIds,sample=new{NativeTitle=m?.Title,NativeArtist=m?.Artist,State=p.PlaybackStatus.ToString(),
         RawPosition=(t.Position-t.StartTime).TotalSeconds,Duration=(t.EndTime-t.StartTime).TotalSeconds,t.LastUpdatedTime,
         CanPlay=p.Controls.IsPlayEnabled,CanPause=p.Controls.IsPauseEnabled,CanPrevious=p.Controls.IsPreviousEnabled,CanNext=p.Controls.IsNextEnabled}});
    return 0;
}
catch(Exception e){Output(new { error=e.GetType().Name,hresult=$"0x{e.HResult:X8}",e.Message,sample=(object?)null });return 0;}
static void Output(object o)=>Console.WriteLine(JsonSerializer.Serialize(o));
