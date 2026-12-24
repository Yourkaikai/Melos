using AFMediaBar.Classes.Models;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Classes.Services.Audio;

namespace AFMediaBar.Classes.Services;

public sealed partial class AudioMonitorService
{
    // Player meters and spectra must never consume frames from the endpoint mix.
    private readonly bool _playerOnly;
    private readonly bool _processLoopbackSupported;
    private volatile string? _playerSource;
    private ApplicationVolumeService.PlayerSessions? _playerSessions;
    private long _refreshSessionsAt;
    private long _checkPlaybackAt;

    internal static AudioMonitorService CreatePlayerOnly(ApplicationVolumeService volumes) =>
        new(volumes, OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348));

    private AudioMonitorService(ApplicationVolumeService volumes, bool processLoopbackSupported)
    {
        _volumes = volumes;
        _playerOnly = true;
        _processLoopbackSupported = processLoopbackSupported;
        _pump = new AudioCapturePump(SamplePlayer, ResetPlayer, 480);
    }

    internal static bool CanFollowPlayer(string? source) =>
        !string.IsNullOrWhiteSpace(source) && MediaSourceKindPolicy.IsSupportedMusicSource(source) &&
        !MediaSourceKindPolicy.IsBrowser(source);

    // Reset invalidates published and in-flight frames before another player uses the slot.
    private bool SelectPlayer(string? source)
    {
        if (!_playerOnly || _disposed || _displaySuspended) return false;
        if (!string.Equals(_playerSource, source, StringComparison.OrdinalIgnoreCase))
        {
            StopPlayer();
            if (!CanFollowPlayer(source)) return false;
            _playerSource = source;
        }
        return _playerSource is not null;
    }

    internal bool GetPlayerMusicBands(string? source, out MusicBandSample sample)
    {
        sample = default;
        return SelectPlayer(source) && Read(AudioCapturePump.Music, [], out sample);
    }

    internal bool GetPlayerSpectrum(MediaSnapshot? current, Span<float> bands)
    {
        if (bands.Length is < 1 or > SpectrumComponentSettings.MaximumBandCount)
            throw new ArgumentOutOfRangeException(nameof(bands));
        var source = current is { IsConnected: true, IsPlaying: true } ? current.SourceId : null;
        // At the minimum 5 Hz the previous request is already 200 ms old.
        if (_processLoopbackSupported && SelectPlayer(source))
            return _pump.Read(bands.Length, bands, out _, maxAgeMs: 250);

        bands.Clear();
        return false;
    }

    internal void StopPlayer()
    {
        if (_playerSource is null) return;
        _playerSource = null;
        _pump.Reset();
    }

    private void ResetPlayer()
    {
        ReleaseCapture();
        _playerSessions?.Dispose();
        _playerSessions = null;
        _refreshSessionsAt = _checkPlaybackAt = _nextProcessProbe = 0;
    }

    private void SamplePlayer(int slot, AudioCapturePump.Frame frame)
    {
        if (_disposed || _displaySuspended || _playerSource is not { } source)
            return;

        long now = Environment.TickCount64;
        try
        {
            // Enumerate only on the worker and only periodically. Session state
            // and process activation stay cached between these slow checks.
            if (now >= _refreshSessionsAt)
            {
                if (_volumes!.TryOpenPlayerSessions(source, out var next))
                {
                    if (next?.ProcessId != _playerSessions?.ProcessId)
                    {
                        ReleaseCapture();
                        _nextProcessProbe = 0;
                    }
                    _playerSessions?.Dispose();
                    _playerSessions = next;
                    _refreshSessionsAt = now + (next is null ? 550 : 1600);
                    _checkPlaybackAt = now + 125;
                }
                else _refreshSessionsAt = now + 125;
            }
            if (_playerSessions is not { } sessions) return;
            if (now >= _checkPlaybackAt)
            {
                if (!sessions.IsPlaying())
                {
                    ResetPlayer();
                    return;
                }
                _checkPlaybackAt = now + 125;
            }
            if (_disposed || _playerSource != source) return;

            if (_processLoopbackSupported && _captureClient is null && now >= _nextProcessProbe)
            {
                _processProbe ??= ProcessActivation.Begin(source, sessions.ProcessId);
                var probe = _processProbe;
                if (!probe.Completed && now - probe.Started < 2500) return;
                _processProbe = null;
                using (probe)
                {
                    if (!probe.Completed || AdoptProcessLoopback(probe) != 0)
                        _nextProcessProbe = now + ProbeCooldownMs;
                }
            }

            if (_captureClient is not null)
            {
                DrainCapturePackets();
                if (now - _lastPacketTick <= 180)
                {
                    // Do not start a song with a meter peak while the first
                    // packet is filling the RMS window; peak and RMS differ.
                    if (_isStreamSilent || _sampleCount < FftSize) return;
                    if (slot == AudioCapturePump.Music) frame.Sample = MeasureMusicBands();
                    else if (slot is > 0 and <= SpectrumComponentSettings.MaximumBandCount)
                        CalculateSpectrum(frame.Bands, slot);
                    else return;
                    frame.Available = true;
                    return;
                }
            }

            // Earlier Windows versions and unavailable process streams can
            // still follow the player's own volume transients. No mix fallback.
            // A session peak has no frequency information. Keep the spectrum silent.
            if (slot != AudioCapturePump.Music) return;
            float peak = sessions.Peak();
            if (peak > 0)
            {
                frame.Sample = new MusicBandSample(peak, peak, 0, 0);
                frame.Available = true;
            }
        }
        catch (Exception)
        {
            // Device removal and expired COM sessions are expected while switching outputs.
            ResetPlayer();
            _refreshSessionsAt = now + 500;
            _nextProcessProbe = now + ProbeCooldownMs;
        }
    }
}
