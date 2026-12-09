using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;

// This witness uses the Windows output mix, not SMTC, Melos, a guessed UI play state, or submitted bytes.
if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
    Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
    Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/heads/qa/real-playback-endpoint-20261209" ||
    !Environment.UserInteractive || Process.GetCurrentProcess().SessionId == 0) return 90;
if (args.Length == 0 || args[0] is not ("inventory" or "selftest" or "observe")) return 91;
using var enumerator = new MMDeviceEnumerator();
try
{
    var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)
        .Select(d => new { d.FriendlyName, State = d.State.ToString() }).ToArray();
    MMDevice? render = null;
    string? error = null;
    try { render = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); }
    catch (COMException e) { error = $"{e.GetType().Name} 0x{e.HResult:X8}"; }
    using (render)
    {
        Write(new { phase = "endpoint", os = Environment.OSVersion.Version.ToString(), arch = RuntimeInformation.OSArchitecture.ToString(),
            process = RuntimeInformation.ProcessArchitecture.ToString(), devices, defaultRender = render?.FriendlyName, error });
        if (args[0] == "inventory") return 0;
        if (render is null || render.State != DeviceState.Active) return 23;
        switch (args[0])
        {
            case "selftest":
                if (args.Length != 3) return 91;
                bool alpha = await PlayKnown(render, Path.GetFullPath(args[1]), "Alpha");
                bool beta = await PlayKnown(render, Path.GetFullPath(args[2]), "Beta");
                return alpha && beta ? 0 : 24;
            case "observe":
                if (args.Length != 2 || !int.TryParse(args[1], out var duration) || duration is < 450 or > 6000) return 91;
                var readback = await Observe(render, duration, null, null);
                Write(new { phase = "external PCM readback", endpoint = render.FriendlyName, readback });
                return 0;
        }
    }
}
catch (Exception e)
{
    Write(new { phase = "audio error", error = e.GetType().Name, hresult = $"0x{e.HResult:X8}", e.Message });
    return 25;
}
return 91;

static async Task<bool> PlayKnown(MMDevice render, string file, string expected)
{
    if (!Path.GetFileName(file).Equals($"MelosQA-Tone-{expected}.wav", StringComparison.Ordinal) || !File.Exists(file))
        throw new ArgumentException("Require the original local synthetic WAV.");
    using var wave = new WaveFileReader(file);
    using var output = new WasapiOut(render, AudioClientShareMode.Shared, true, 80);
    output.Init(wave);
    var quiet = await Observe(render, 450, null, null);
    var before = wave.Position;
    var data = await Observe(render, 1500, () => output.Play(), () => output.Stop());
    var after = wave.Position;
    int correct = expected == "Alpha" ? data.Alpha : data.Beta;
    int other = expected == "Alpha" ? data.Beta : data.Alpha;
    bool pass = correct >= 5 && other == 0 && quiet.Alpha == 0 && quiet.Beta == 0;
    Write(new { phase = "independent local WAV", expected, pass, before, after, quiet, data });
    return pass;
}

static async Task<ToneCounts> Observe(MMDevice render, int durationMs, Action? begin, Action? end)
{
    using var recorder = new WasapiLoopbackCapture(render);
    // The newer WASAPI audio engine does the shared-rate adaptation, not a test fake.
    recorder.WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    var observed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
    var math = new ToneCounter();
    recorder.DataAvailable += (_, e) =>
    {
        for (var i = 0; i + 7 < e.BytesRecorded; i += 8)
        {
            float value = BitConverter.ToSingle(e.Buffer, i);
            math.Sample(float.IsFinite(value) ? value : 0f);
        }
    };
    recorder.RecordingStopped += (_, e) => observed.TrySetResult(e.Exception);
    recorder.StartRecording();
    try
    {
        if (begin is not null) await Task.Delay(100);
        begin?.Invoke();
        await Task.Delay(durationMs);
    }
    finally { end?.Invoke(); recorder.StopRecording(); }
    var last = await observed.Task.WaitAsync(TimeSpan.FromSeconds(3));
    if (last is not null) throw last;
    return math.Result();
}

static void Write(object r) => Console.WriteLine(JsonSerializer.Serialize(r));

sealed class ToneCounter
{
    private const int Window = 4800;
    private static readonly double[] CosA = Enumerable.Range(0, Window).Select(i => Math.Cos(2*Math.PI*440*i/48000)).ToArray();
    private static readonly double[] SinA = Enumerable.Range(0, Window).Select(i => Math.Sin(2*Math.PI*440*i/48000)).ToArray();
    private static readonly double[] CosB = Enumerable.Range(0, Window).Select(i => Math.Cos(2*Math.PI*660*i/48000)).ToArray();
    private static readonly double[] SinB = Enumerable.Range(0, Window).Select(i => Math.Sin(2*Math.PI*660*i/48000)).ToArray();
    private long _frames;
    private int _i, _alpha, _beta, _quiet, _other;
    private double _aRe, _aIm, _bRe, _bIm, _energy;
    public void Sample(float signal)
    {
        _frames++;
        _aRe += signal*CosA[_i]; _aIm += signal*SinA[_i];
        _bRe += signal*CosB[_i]; _bIm += signal*SinB[_i];
        _energy += signal*signal;
        if (++_i != Window) return;
        double ampA = 2 * Math.Sqrt(_aRe*_aRe+_aIm*_aIm)/Window;
        double ampB = 2 * Math.Sqrt(_bRe*_bRe+_bIm*_bIm)/Window;
        double rms = Math.Sqrt(_energy/Window);
        if (rms < 0.0005) _quiet++;
        else if (ampA > 0.002 && ampA > ampB*5 && ampA > rms*1.1) _alpha++;
        else if (ampB > 0.002 && ampB > ampA*5 && ampB > rms*1.1) _beta++;
        else _other++;
        _i=0; _aRe=_aIm=_bRe=_bIm=_energy=0;
    }
    public ToneCounts Result() => new(_frames, _alpha, _beta, _quiet, _other);
}
record ToneCounts(long Frames, int Alpha, int Beta, int Quiet, int Other);
