using AFMediaBar.Classes.Services.Audio;

namespace AFMediaBar.Classes.Services;

public sealed partial class AudioMonitorService
{
    // A dedicated pump and sample ring: the endpoint monitor may still be used by
    // the taskbar, but an endpoint frame can never be published to Focus.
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
        !MediaSourceKindPolicy.IsBrowser(source) &&
        !source.Contains("_crx_", StringComparison.OrdinalIgnoreCase) &&
        !source.StartsWith(YouTubeMusicFavorite.WebSource, StringComparison.OrdinalIgnoreCase) &&
        !source.Contains("://", StringComparison.Ordinal);

    // Called on the Focus dispatcher. Reset invalidates both published frames
    // and in-flight samples before a new player can use the same pump slot.
    internal bool GetPlayerMusicBands(string? source, out MusicBandSample sample)
    {
        sample = default;
        if (!_playerOnly || _disposed || _displaySuspended) return false;
        if (!string.Equals(_playerSource, source, StringComparison.OrdinalIgnoreCase))
        {
            StopPlayer();
            if (!CanFollowPlayer(source)) return false;
            _playerSource = source;
        }
        return _playerSource is not null && Read(AudioCapturePump.Music, [], out sample);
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

    internal static int ProcessRetryDelay(int hresult) =>
        unchecked((uint)hresult) is 0x88890004 or 0x88890010 or 0x88890026 or 0x80010108 or 0x80070490
            ? 600 : ProbeCooldownMs;

    private void SamplePlayer(int slot, AudioCapturePump.Frame frame)
    {
        if (_disposed || _displaySuspended || _playerSource is not { } source || slot != AudioCapturePump.Music)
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
                    if (!probe.Completed) _nextProcessProbe = now + ProbeCooldownMs;
                    else if (AdoptProcessLoopback(probe) is var hr && hr != 0)
                        _nextProcessProbe = now + ProcessRetryDelay(hr);
                }
            }

            if (_captureClient is not null)
            {
                DrainCapturePackets();
                if (now - _lastArrivalTick >= SilentWindowMs)
                {
                    ReleaseCapture();
                    _nextProcessProbe = now + 600;
                }
                else if (now - _lastPacketTick <= 180)
                {
                    // Do not start a song with a meter peak while the first
                    // packet is filling the RMS window; peak and RMS differ.
                    if (_isStreamSilent || _sampleCount < FftSize) return;
                    frame.Sample = MeasureMusicBands();
                    frame.Available = true;
                    return;
                }
            }

            // Earlier Windows versions and unavailable process streams can
            // still follow the player's own volume transients. No mix fallback.
            float peak = sessions.Peak();
            if (peak > 0)
            {
                frame.Sample = new MusicBandSample(peak, peak, 0, 0);
                frame.Available = true;
            }
        }
        catch (Exception error)
        {
            // Device removal and expired COM sessions are expected while switching outputs.
            ResetPlayer();
            _refreshSessionsAt = now + 500;
            _nextProcessProbe = now + ProcessRetryDelay(error.HResult);
        }
    }
}
