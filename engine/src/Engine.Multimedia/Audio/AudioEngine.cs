using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Multimedia.Native;
using SDL3;

namespace Engine.Multimedia.Audio;

/// <summary>
/// A decoded, reusable sound owned by the engine that loaded it. Disposing it stops and detaches
/// every track it is assigned to, then frees its samples.
/// </summary>
public sealed class Sound : IDisposable
{
    internal Sound(AudioEngine owner, IntPtr handle)
    {
        Owner = owner;
        Handle = handle;
    }

    internal AudioEngine Owner { get; }

    internal IntPtr Handle { get; set; }

    public bool IsDisposed => Handle == IntPtr.Zero;

    public void Dispose() => Owner.Release(this);
}

/// <summary>
/// One mixing voice, owned by one engine. It plays only that engine's sounds; several tracks may
/// play the same sound. Disposing it stops it and leaves the sound loaded.
/// </summary>
public sealed class AudioTrack : IDisposable
{
    private readonly AudioEngine _owner;
    private IntPtr _handle;

    internal AudioTrack(AudioEngine owner, IntPtr handle)
    {
        _owner = owner;
        _handle = handle;
    }

    private IntPtr Handle => _handle != IntPtr.Zero ? _handle : throw new ObjectDisposedException(nameof(AudioTrack));

    /// <summary>The sound currently assigned, playing or not.</summary>
    public Sound? Sound { get; private set; }

    public bool IsDisposed => _handle == IntPtr.Zero;

    public bool IsPlaying => Mixer.TrackPlaying(Handle);

    /// <summary>Sample frames consumed by the mixer since the start of the sound.</summary>
    public long PositionFrames => Mixer.GetTrackPlaybackPosition(Handle);

    public void Play(Sound sound, int loops = 0)
    {
        ArgumentNullException.ThrowIfNull(sound);
        var handle = Handle;
        if (!ReferenceEquals(sound.Owner, _owner))
        {
            throw new MultimediaException("audio.ownership", "a track plays only sounds loaded by its own engine");
        }

        ObjectDisposedException.ThrowIf(sound.IsDisposed, sound);
        if (!Mixer.SetTrackAudio(handle, sound.Handle))
        {
            throw MultimediaException.Sdl("audio.play", "MIX_SetTrackAudio");
        }

        Sound = sound;
        if (!Mixer.SetTrackLoops(handle, loops) || !Mixer.PlayTrack(handle, 0))
        {
            throw MultimediaException.Sdl("audio.play", "MIX_PlayTrack");
        }
    }

    public void Stop()
    {
        if (!Mixer.StopTrack(Handle, 0))
        {
            throw MultimediaException.Sdl("audio.stop", "MIX_StopTrack");
        }
    }

    public void SetGain(float gain)
    {
        if (!Mixer.SetTrackGain(Handle, gain))
        {
            throw MultimediaException.Sdl("audio.gain", "MIX_SetTrackGain");
        }
    }

    public void Dispose() => _owner.Release(this);

    internal void Detach()
    {
        Stop();
        if (!Mixer.SetTrackAudio(Handle, IntPtr.Zero))
        {
            throw MultimediaException.Sdl("audio.release", "MIX_SetTrackAudio(NULL)");
        }

        Sound = null;
    }

    internal void Destroy()
    {
        if (_handle != IntPtr.Zero)
        {
            Mixer.DestroyTrack(_handle);
            _handle = IntPtr.Zero;
            Sound = null;
        }
    }
}

/// <summary>
/// SDL_mixer over float samples, either on the default playback device or mixing into memory.
/// Playback is presentation only and unrelated to any simulated notion of noise. The engine owns
/// its sounds and tracks: dispose them individually when no longer needed, or all at once by
/// disposing the engine. Not thread safe.
/// </summary>
public sealed partial class AudioEngine : IDisposable
{
    private readonly SdlRuntime _runtime;
    private readonly HashSet<AudioTrack> _tracks = [];
    private readonly HashSet<Sound> _sounds = [];
    private IntPtr _mixer;

    private AudioEngine(SdlRuntime runtime, IntPtr mixer, bool offline, int channels, int frequency)
    {
        _runtime = runtime;
        _mixer = mixer;
        IsOffline = offline;
        Channels = channels;
        Frequency = frequency;
    }

    public bool IsOffline { get; }

    public int Channels { get; }

    public int Frequency { get; }

    public string DriverName => IsOffline ? "memory" : SDL.GetCurrentAudioDriver() ?? "unknown";

    /// <summary>Tracks created and not yet released.</summary>
    public int LiveTracks => _tracks.Count;

    /// <summary>Sounds loaded and not yet released.</summary>
    public int LiveSounds => _sounds.Count;

    /// <summary>Opens the default playback endpoint; fails when there is none.</summary>
    public static AudioEngine OpenDevice() => Create(offline: false, 2, 48000);

    /// <summary>Mixes into memory; needs no audio endpoint.</summary>
    public static AudioEngine CreateOffline(int channels = 2, int frequency = 48000) => Create(offline: true, channels, frequency);

    private static unsafe AudioEngine Create(bool offline, int channels, int frequency)
    {
        var runtime = SdlRuntime.Initialize(video: false, audio: !offline);
        var initialized = false;
        try
        {
            if (!Mixer.Init())
            {
                throw MultimediaException.Sdl("audio.init", "MIX_Init");
            }

            initialized = true;
            var spec = new SDL.AudioSpec { Format = SDL.AudioFormat.AudioF32LE, Channels = channels, Freq = frequency };
            var mixer = offline
                ? Mixer.CreateMixer((IntPtr)(&spec))
                : Mixer.CreateMixerDevice(SDL.AudioDeviceDefaultPlayback, (IntPtr)(&spec));
            if (mixer == IntPtr.Zero)
            {
                throw MultimediaException.Sdl(offline ? "audio.mixer" : "audio.device", "creating the mixer");
            }

            var actual = default(SDL.AudioSpec);
            if (!Mixer.GetMixerFormat(mixer, (IntPtr)(&actual)))
            {
                Mixer.DestroyMixer(mixer);
                throw MultimediaException.Sdl("audio.mixer", "MIX_GetMixerFormat");
            }

            return new AudioEngine(runtime, mixer, offline, actual.Channels, actual.Freq);
        }
        catch
        {
            if (initialized)
            {
                Mixer.Quit();
            }

            runtime.Dispose();
            throw;
        }
    }

    public Sound LoadFile(string path)
    {
        ThrowIfDisposed();
        return Own(Mixer.LoadAudio(_mixer, path, true), $"loading '{path}'");
    }

    /// <summary>Copies interleaved float PCM.</summary>
    public unsafe Sound LoadPcm(ReadOnlySpan<float> samples, int channels, int frequency)
    {
        ThrowIfDisposed();
        if (channels <= 0 || frequency <= 0 || samples.IsEmpty || samples.Length % channels != 0)
        {
            throw new MultimediaException("audio.pcm", "PCM needs whole frames, positive channels and frequency");
        }

        var spec = new SDL.AudioSpec { Format = SDL.AudioFormat.AudioF32LE, Channels = channels, Freq = frequency };
        fixed (float* data = samples)
        {
            return Own(LoadRawAudio(_mixer, data, (nuint)(samples.Length * sizeof(float)), &spec), "loading PCM");
        }
    }

    public AudioTrack CreateTrack()
    {
        ThrowIfDisposed();
        var handle = Mixer.CreateTrack(_mixer);
        if (handle == IntPtr.Zero)
        {
            throw MultimediaException.Sdl("audio.track", "MIX_CreateTrack");
        }

        var track = new AudioTrack(this, handle);
        _tracks.Add(track);
        return track;
    }

    public void SetMasterGain(float gain)
    {
        ThrowIfDisposed();
        if (!Mixer.SetMixerGain(_mixer, gain))
        {
            throw MultimediaException.Sdl("audio.gain", "MIX_SetMixerGain");
        }
    }

    /// <summary>Mixes the next <paramref name="frames"/> frames into memory (offline engines only).</summary>
    public unsafe float[] Render(int frames)
    {
        ThrowIfDisposed();
        if (!IsOffline)
        {
            throw new MultimediaException("audio.render", "only an offline mixer can render into memory");
        }

        var samples = new float[checked(frames * Channels)];
        fixed (float* data = samples)
        {
            if (Mixer.Generate(_mixer, (IntPtr)data, samples.Length * sizeof(float)) < 0)
            {
                throw MultimediaException.Sdl("audio.render", "MIX_Generate");
            }
        }

        return samples;
    }

    private Sound Own(IntPtr handle, string operation)
    {
        if (handle == IntPtr.Zero)
        {
            throw MultimediaException.Sdl("audio.load", operation);
        }

        var sound = new Sound(this, handle);
        _sounds.Add(sound);
        return sound;
    }

    // Release is a no-op for anything already released, including by engine disposal.
    internal void Release(AudioTrack track)
    {
        if (_tracks.Remove(track))
        {
            track.Destroy();
        }
    }

    internal void Release(Sound sound)
    {
        if (!_sounds.Contains(sound))
        {
            return;
        }

        foreach (var track in _tracks.Where(t => ReferenceEquals(t.Sound, sound)))
        {
            track.Detach();
        }

        _sounds.Remove(sound);
        Mixer.DestroyAudio(sound.Handle);
        sound.Handle = IntPtr.Zero;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_mixer == IntPtr.Zero, this);

    public void Dispose()
    {
        if (_mixer == IntPtr.Zero)
        {
            return;
        }

        foreach (var track in _tracks)
        {
            track.Destroy();
        }

        foreach (var sound in _sounds)
        {
            Mixer.DestroyAudio(sound.Handle);
            sound.Handle = IntPtr.Zero;
        }

        _tracks.Clear();
        _sounds.Clear();
        Mixer.DestroyMixer(_mixer);
        _mixer = IntPtr.Zero;
        Mixer.Quit();
        _runtime.Dispose();
    }

    // Declared here because the binding passes "in IntPtr" where the C API takes
    // const SDL_AudioSpec*, which would hand native code a pointer to a pointer.
    [LibraryImport("SDL3_mixer", EntryPoint = "MIX_LoadRawAudio")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe partial IntPtr LoadRawAudio(IntPtr mixer, float* data, nuint length, SDL.AudioSpec* spec);
}
