namespace AFMediaBar.Classes.Services.Layout;

/// <summary>
/// Coordinates content requests before they reach the capsule spring. Expansion makes room immediately;
/// contraction waits for stable content, and interaction keeps the controls under the pointer still.
/// All times are monotonic milliseconds supplied by the host.
/// </summary>
public sealed class CapsuleResizeCoordinator
{
    public const double ExpansionThresholdDip = 2;
    public const double ContractionThresholdDip = 10;
    public const double ContractionDelayMilliseconds = 180;
    public const double InteractionReleaseDelayMilliseconds = 100;

    private double? _pendingTarget;
    private double _pendingReadyAt;
    private double _duration;
    private bool _interacting;

    public bool IsInitialized { get; private set; }
    public double Value { get; private set; }
    public double Velocity { get; private set; }
    public double Target { get; private set; }
    public double RequestedLength { get; private set; }
    public bool IsAnimating { get; private set; }
    public bool HasPending => _pendingTarget.HasValue;
    public bool IsInteracting => _interacting;

    public void Reset(double value)
    {
        Value = Target = RequestedLength = double.IsFinite(value) ? Math.Max(1, value) : 1;
        Velocity = 0;
        IsAnimating = false;
        IsInitialized = true;
        _pendingTarget = null;
        _interacting = false;
    }

    public void Request(double target, double now, bool interacting = false, bool force = false, bool animate = true)
    {
        if (!double.IsFinite(target)) return;
        target = Math.Max(1, target);
        if (!IsInitialized || !animate)
        {
            Reset(target);
            return;
        }

        SetInteraction(interacting, now);
        RequestedLength = target;
        if (force)
        {
            _pendingTarget = null;
            Begin(target);
            return;
        }

        if (_interacting)
        {
            _pendingTarget = target;
            return;
        }

        double change = target - Target;
        if (change >= ExpansionThresholdDip)
        {
            _pendingTarget = null;
            Begin(target);
        }
        else if (change <= -ContractionThresholdDip)
        {
            // Duplicate snapshots and subpixel measurement noise must not keep pushing the deadline back.
            if (!_pendingTarget.HasValue || Math.Abs(_pendingTarget.Value - target) >= ExpansionThresholdDip)
                _pendingReadyAt = now + ContractionDelayMilliseconds;
            _pendingTarget = target;
        }
        else
        {
            _pendingTarget = null;
        }
    }

    public void SetInteraction(bool interacting, double now)
    {
        if (_interacting == interacting) return;
        _interacting = interacting;
        if (interacting)
        {
            if (IsAnimating || HasPending)
                _pendingTarget = RequestedLength;
            // A moving hit target must stop as soon as the user reaches for it.
            Target = Value;
            Velocity = 0;
            IsAnimating = false;
        }
        else if (HasPending)
        {
            _pendingReadyAt = now + InteractionReleaseDelayMilliseconds;
        }
    }

    public double? PendingDelayMilliseconds(double now) =>
        HasPending && !_interacting ? Math.Max(0, _pendingReadyAt - now) : null;

    public void CommitPending(double now)
    {
        if (!HasPending || _interacting || now < _pendingReadyAt) return;
        double target = _pendingTarget!.Value;
        _pendingTarget = null;
        double change = target - Target;
        if (change >= ExpansionThresholdDip || change <= -ContractionThresholdDip)
            Begin(target);
    }

    public void Advance(double elapsedMilliseconds)
    {
        if (!IsAnimating) return;
        var frame = MediaBarSizeAnimationCalculator.AdvanceSpring(Value, Velocity, Target, elapsedMilliseconds, _duration);
        Value = frame.Value;
        Velocity = frame.Velocity;
        IsAnimating = !frame.IsCompleted;
    }

    /// <summary>Safety bounds take precedence over animation, delayed shrink and pointer retention.</summary>
    public void RestrictMaximum(double maximum)
    {
        if (!IsInitialized || !double.IsFinite(maximum) || maximum <= 0) return;
        RequestedLength = Math.Min(RequestedLength, maximum);
        if (_pendingTarget.HasValue) _pendingTarget = Math.Min(_pendingTarget.Value, maximum);
        if (Value > maximum)
        {
            Value = maximum;
            Velocity = 0;
        }
        if (Target > maximum) Begin(maximum);
        if (Math.Abs(Value - Target) < 0.01 && Math.Abs(Velocity) < 0.01)
            IsAnimating = false;
    }

    private void Begin(double target)
    {
        Target = target;
        double distance = Math.Abs(target - Value);
        _duration = MediaBarSizeAnimationCalculator.ResolveDuration(distance, target < Value);
        if (distance < 0.01)
        {
            Value = target;
            Velocity = 0;
            IsAnimating = false;
        }
        else
        {
            IsAnimating = true;
        }
    }
}
