namespace Engine.Multimedia.Appearance;

/// <summary>
/// A clip position as a pure function of a caller-supplied presentation clock: origin, position at
/// that origin and rate. Nothing ticks, so an instance that was offscreen for any time samples
/// correctly when it is next asked. Positions are unwrapped clip seconds; wrapping and holding
/// belong to the timeline. Reverse playback is not supported.
/// </summary>
public struct Playback
{
    private double _clock;
    private double _position;
    private double _rate;
    private bool _paused;

    public static Playback Start(double now, double position = 0, double rate = 1)
    {
        Finite(now);
        Finite(position);
        Speed(rate);
        return new Playback { _clock = now, _position = position, _rate = rate };
    }

    public readonly double Rate => _rate;

    public readonly bool IsPaused => _paused;

    public readonly double PositionAt(double now)
    {
        Finite(now);
        return _paused ? _position : _position + ((now - _clock) * _rate);
    }

    public void Pause(double now)
    {
        _position = PositionAt(now);
        _clock = now;
        _paused = true;
    }

    public void Resume(double now)
    {
        _position = PositionAt(now);
        _clock = now;
        _paused = false;
    }

    public void Seek(double now, double position)
    {
        Finite(now);
        Finite(position);
        _clock = now;
        _position = position;
    }

    public void SetRate(double now, double rate)
    {
        Speed(rate);
        _position = PositionAt(now);
        _clock = now;
        _rate = rate;
    }

    private static void Finite(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new MultimediaException("playback.position", "clock and position values must be finite");
        }
    }

    private static void Speed(double rate)
    {
        if (!double.IsFinite(rate) || rate < 0)
        {
            throw new MultimediaException("playback.rate", "rate must be finite and not negative");
        }
    }
}
