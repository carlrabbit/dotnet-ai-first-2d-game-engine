namespace Engine.Multimedia.Appearance;

/// <summary>
/// The one clock of a synchronized interaction. The game owns it and hands it to each participant's
/// <see cref="AppearanceInstance.TryJoin"/>; every participant samples shared time from it, so
/// pause, resume, seek and rate changes apply to all of them together.
/// </summary>
public sealed class SharedTimeline
{
    private Playback _clock;

    /// <summary>
    /// Starts at shared time <paramref name="time"/> when the presentation clock reads
    /// <paramref name="now"/>. A later <paramref name="now"/> than the current one schedules a start.
    /// </summary>
    public SharedTimeline(double now, double time = 0, double rate = 1) => _clock = Playback.Start(now, Position(time), rate);

    public double Rate => _clock.Rate;

    public bool IsPaused => _clock.IsPaused;

    /// <summary>Seeks so far; participants use it to skip the events a seek passed over.</summary>
    internal int Seeks { get; private set; }

    internal double SeekTime { get; private set; }

    public double TimeAt(double now) => _clock.PositionAt(now);

    public void Pause(double now) => _clock.Pause(now);

    public void Resume(double now) => _clock.Resume(now);

    public void Seek(double now, double time)
    {
        _clock.Seek(now, Position(time));
        SeekTime = time;
        Seeks++;
    }

    public void SetRate(double now, double rate) => _clock.SetRate(now, rate);

    private static double Position(double time) =>
        time >= 0 ? time : throw new MultimediaException("playback.position", "a shared time must not be negative");
}
