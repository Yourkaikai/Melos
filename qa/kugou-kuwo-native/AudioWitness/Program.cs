using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

// This witness uses the Windows output mix, not SMTC, Melos, a guessed UI play state, or submitted bytes.
if (Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") != "github-hosted" ||
    Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true" ||
    Environment.GetEnvironmentVariable("GITHUB_REF") != "refs/heads/qa/melos-kugou-kuwo-native-20261209" ||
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
            process = RuntimeInformation.ProcessArchitecture.ToString(), devices, defaultRender = render?.FriendlyName,
            volume = render is null ? null : DescribeVolume(render), error });
        if (args[0] == "inventory") return 0;
        if (render is null || render.State != DeviceState.Active) return 23;
        switch (args[0])
        {
            case "selftest":
                if (args.Length != 3) return 91;
                var alpha = await PlayKnown(render, Path.GetFullPath(args[1]), "Alpha");
                var beta = await PlayKnown(render, Path.GetFullPath(args[2]), "Beta");
                return alpha.pcm && beta.pcm ? 0 : alpha.clock && beta.clock ? 26 : 24;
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

static async Task<(bool pcm, bool clock)> PlayKnown(MMDevice render, string file, string expected)
{
    if (!Path.GetFileName(file).Equals($"MelosQA-Tone-{expected}.wav", StringComparison.Ordinal) || !File.Exists(file))
        throw new ArgumentException("Require the original local synthetic WAV.");
    using var wave = new WaveFileReader(file);
    if (wave.WaveFormat is not { BitsPerSample: 16, Channels: 1, SampleRate: 44100 })
        throw new InvalidDataException("WAV fixture must keep original PCM format.");
    var srcMath = new ToneCounter(44100);
    var firstChunk = new byte[8820];
    int read = wave.Read(firstChunk, 0, firstChunk.Length);
    for (int i=0;i+1<read;i+=2) srcMath.Sample(BitConverter.ToInt16(firstChunk,i)/32768f);
    var fingerprint = srcMath.Result();
    bool rightSource = expected=="Alpha" ? fingerprint.Alpha==1 : fingerprint.Beta==1;
    if (!rightSource) throw new InvalidDataException("Wrong synthetic source tone.");
    wave.Position = 0;
    var stereo = new MonoToStereoSampleProvider(new WdlResamplingSampleProvider(wave.ToSampleProvider(),48000));
    using var output = new WasapiOut(render, AudioClientShareMode.Shared, true, 80);
    output.Init(stereo.ToWaveProvider());
    var quiet = await Observe(render, 450, null, null);
    long nativeFirst=0, nativeLast=0;
    Task captureClock = Task.CompletedTask;
    var timer = new Stopwatch();
    var data = await Observe(render, 1750, () =>
    {
        output.Play();
        timer.Start();
        captureClock = ReadClock();
    }, () => output.Stop());
    await captureClock;
    double nativeAdvanceSeconds = (nativeLast-nativeFirst)/(double)output.OutputWaveFormat.AverageBytesPerSecond;
    int correct = expected == "Alpha" ? data.Alpha : data.Beta;
    int other = expected == "Alpha" ? data.Beta : data.Alpha;
    bool pcm = correct >= 5 && other == 0 && quiet.Alpha == 0 && quiet.Beta == 0;
    // WasapiOut.GetPosition queries IAudioClock on this actual render client. WaveFileReader.Position is separate.
    bool clock = nativeFirst > 0 && nativeAdvanceSeconds is >= 0.48 and <= 1.50;
    Write(new { phase = "independent local WAV", expected, rightSource, pcm, clock, nativeFirst, nativeLast, nativeAdvanceSeconds,
        hardwareClockReadFrom = "WASAPI IAudioClock via WasapiOut.GetPosition", sourceBytesRead = wave.Position,
        wallMs = timer.ElapsedMilliseconds, quiet, data });
    return (pcm,clock);

    async Task ReadClock()
    {
        await Task.Delay(370);
        if(output.PlaybackState != PlaybackState.Playing) return;
        nativeFirst = output.GetPosition();
        await Task.Delay(760);
        if(output.PlaybackState == PlaybackState.Playing) nativeLast = output.GetPosition();
        timer.Stop();
    }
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

static object DescribeVolume(MMDevice device)
{
    try { return new { muted=device.AudioEndpointVolume.Mute, master=device.AudioEndpointVolume.MasterVolumeLevelScalar }; }
    catch (Exception e) { return new { error=e.GetType().Name, hresult=$"0x{e.HResult:X8}" }; }
}
static void Write(object r) => Console.WriteLine(JsonSerializer.Serialize(r));

sealed class ToneCounter
{
    private readonly int Window;
    private readonly double[] CosA, SinA, CosB, SinB;
    private long _frames;
    private double _peak;
    public ToneCounter(int sampleRate=48000)
    {
        Window = sampleRate/10;
        CosA = Enumerable.Range(0, Window).Select(i => Math.Cos(2*Math.PI*440*i/sampleRate)).ToArray();
        SinA = Enumerable.Range(0, Window).Select(i => Math.Sin(2*Math.PI*440*i/sampleRate)).ToArray();
        CosB = Enumerable.Range(0, Window).Select(i => Math.Cos(2*Math.PI*660*i/sampleRate)).ToArray();
        SinB = Enumerable.Range(0, Window).Select(i => Math.Sin(2*Math.PI*660*i/sampleRate)).ToArray();
    }
    private int _i, _alpha, _beta, _quiet, _other;
    private double _aRe, _aIm, _bRe, _bIm, _energy;
    public void Sample(float signal)
    {
        _frames++;
        _peak=Math.Max(_peak,Math.Abs(signal));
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
    public ToneCounts Result() => new(_frames, _alpha, _beta, _quiet, _other, _peak);
}
record ToneCounts(long Frames, int Alpha, int Beta, int Quiet, int Other, double Peak);
