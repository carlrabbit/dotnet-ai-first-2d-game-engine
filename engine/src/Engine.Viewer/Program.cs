using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Engine.Multimedia;
using Engine.Multimedia.Audio;
using Engine.Multimedia.Input;
using Engine.Multimedia.Native;
using Engine.Multimedia.Rendering;
using Engine.Viewer;
using SDL3;

const string Usage = """
    usage: Engine.Viewer <command> [options]
      info                                       loaded versions and GPU device
      capture --scene NAME --out DIR [--frames N]    offscreen, no window
      window  --scene NAME [--frames N] [--out DIR]  interactive window
      verify  --manifest FILE --checks FILE [--out FILE]  headless load and queries of an exported manifest
      register --manifest FILE [--profile hv05] [--out DIR]  native frames against produced registration
                                               NAME: overhead oblique rain smoke yard-overhead yard-oblique
                                                     terrain-overhead terrain-oblique
                                                     navigation-overhead navigation-oblique
                                                     manifest (--manifest FILE [--profile hv05]
                                                               [--target X,Y,Z] [--zoom Z])
      present-check [--out FILE]                 on-screen color of a mixed frame
      input-smoke --out FILE                     native window-message input check
      audio-smoke [--out FILE]                   default playback device check
    options: --backend direct3d12|vulkan  --width 640  --height 480  --packages DIR
    window keys: arrows pan, wheel zoom, space sound, escape quit
    """;

if (args.Length == 0)
{
    Console.Error.WriteLine(Usage);
    return 2;
}

var options = new Dictionary<string, string>(StringComparer.Ordinal);
for (var i = 1; i + 1 < args.Length; i += 2)
{
    options[args[i]] = args[i + 1];
}

string Option(string name, string fallback) => options.GetValueOrDefault(name, fallback);
int Number(string name, int fallback) => int.Parse(Option(name, fallback.ToString(System.Globalization.CultureInfo.InvariantCulture)), System.Globalization.CultureInfo.InvariantCulture);
var backend = options.GetValueOrDefault("--backend");
var width = Number("--width", 640);
var height = Number("--height", 480);
var json = new JsonSerializerOptions { WriteIndented = true };

void Report(object report, string? path)
{
    var text = JsonSerializer.Serialize(report, json);
    Console.WriteLine(text);
    if (path is not null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, text);
    }
}

try
{
    switch (args[0])
    {
        case "info":
            {
                using var device = GraphicsDevice.Create(backend);
                Report(new { versions = NativeVersions.Query(), gpu = device.Diagnostics }, options.GetValueOrDefault("--out"));
                return 0;
            }

        case "verify":
            {
                if (!options.TryGetValue("--manifest", out var manifest) || !options.TryGetValue("--checks", out var checks))
                {
                    Console.Error.WriteLine("verify needs --manifest and --checks");
                    return 2;
                }

                var report = ManifestRoute.Verify(manifest, ManifestChecks.Load(checks));
                Report(report, options.GetValueOrDefault("--out"));
                return report.Passed ? 0 : 1;
            }

        case "register":
            {
                if (!options.TryGetValue("--manifest", out var manifest))
                {
                    Console.Error.WriteLine("register needs --manifest");
                    return 2;
                }

                var output = options.GetValueOrDefault("--out");
                var report = RegistrationRun.Run(manifest, Option("--profile", "hv05"), backend, output);
                Report(report, output is null ? null : Path.Combine(output, "registration.json"));
                return 0;
            }

        case "capture":
        case "window":
            return Render(args[0] == "window");

        case "input-smoke":
            return InputSmoke();

        case "audio-smoke":
            return AudioSmoke();

        case "present-check":
            {
                if (!OperatingSystem.IsWindows())
                {
                    Console.Error.WriteLine("present-check reads the Win32 desktop and needs Windows");
                    return 1;
                }

                var report = PresentCheck.Run(backend, out var matched);
                Report(report, options.GetValueOrDefault("--out"));
                return matched ? 0 : 1;
            }

        default:
            Console.Error.WriteLine(Usage);
            return 2;
    }
}
catch (Exception exception) when (exception is MultimediaException or Engine.Simulation.SimulationException or IOException or JsonException)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

int Render(bool interactive)
{
    var name = Option("--scene", "overhead");
    var packages = Option("--packages", string.Empty);
    var scene = name == "manifest"
        ? ManifestRoute.Demo(
            Option("--manifest", string.Empty),
            Option("--profile", "hv05"),
            Vector(Option("--target", "0,0,0")),
            float.Parse(Option("--zoom", "1"), System.Globalization.CultureInfo.InvariantCulture))
        : name.StartsWith("yard", StringComparison.Ordinal)
        ? PhysicalScene.Demo(name, packages.Length > 0 ? packages : PhysicalScene.FindFixtures())
        : name.StartsWith("navigation", StringComparison.Ordinal)
            ? NavigationDemo.Demo(name, packages.Length > 0 ? packages : TerrainDemo.FindFixtures())
            : name.StartsWith("terrain", StringComparison.Ordinal)
            ? TerrainDemo.Demo(name, packages.Length > 0 ? packages : TerrainDemo.FindFixtures())
            : DemoScenes.Load(name, packages.Length > 0 ? packages : DemoScenes.FindPackages());
    var output = options.GetValueOrDefault("--out");
    var frames = Number("--frames", interactive ? 0 : 1);
    if (!interactive && (output is null || frames <= 0))
    {
        Console.Error.WriteLine("capture needs --out and a positive --frames");
        return 2;
    }

    using var device = GraphicsDevice.Create(backend);
    var rain = scene.Rain;
    var smoke = scene.Smoke;
    using var renderer = new SpriteRenderer(device, scene.Packages, new RendererOptions { Effects = rain?.Visuals ?? smoke?.Visuals ?? [] });
    var frame = new FramePreparer(renderer.Atlas, renderer.Effects);
    var simulated = 0.0;
    using var target = renderer.CreateTarget(width, height);
    using var window = interactive ? new GameWindow(device, $"Engine viewer: {scene.Name}", width, height) : null;
    using var audio = interactive ? TryOpenAudio() : null;
    var beep = audio?.LoadPcm(Tone(440, 0.15f), 1, 48000);
    var voice = audio?.CreateTrack();

    var pan = new AxisAction("pan-x");
    var rise = new AxisAction("pan-y");
    var zoom = new DeltaAction("zoom");
    var sound = new ButtonAction("sound");
    var quit = new ButtonAction("quit");
    var resolver = new ActionResolver(new ActionContext("view")
        .Bind(pan, Key.Left, Key.Right)
        .Bind(rise, Key.Down, Key.Up)
        .Bind(zoom, DeltaSource.Wheel)
        .Bind(sound, Key.Space)
        .Bind(quit, Key.Escape));
    var state = new InputState();
    var camera = scene.Camera;
    var rendered = 0;
    var presented = 0;
    var clock = System.Diagnostics.Stopwatch.StartNew();

    while (frames <= 0 || rendered < frames)
    {
        if (window is not null)
        {
            state.BeginFrame();
            SdlInputSource.Poll(e =>
            {
                state.Apply(e);
                resolver.Handle(e);
            });
            var actions = resolver.EndFrame();
            if (state.QuitRequested || actions[quit].Pressed > 0)
            {
                break;
            }

            if (actions[sound].Pressed > 0 && beep is not null)
            {
                voice!.Play(beep);
            }

            var step = 0.08f / camera.Zoom;
            camera = camera with
            {
                Target = camera.Target + (camera.Basis.Right * actions[pan] * step) + (camera.Basis.Up * actions[rise] * step),
                Zoom = Math.Clamp(camera.Zoom * MathF.Pow(1.1f, actions[zoom].Y), 0.25f, 8f),
            };
        }

        // Presentation clock: 8 animation frames per second in the window, one per capture otherwise.
        var animation = interactive ? (int)(clock.Elapsed.TotalSeconds * 8) % scene.Frames : rendered % scene.Frames;
        var clear = new Vector4(0.08f, 0.09f, 0.11f, 1);
        FrameStats stats;
        if (rain is null && smoke is null && scene.Field is null)
        {
            stats = renderer.Render(target, scene.Instances(animation), camera, clear, window);
        }
        else
        {
            // The game advances its own effects: 30 steps per captured frame second.
            var now = interactive ? clock.Elapsed.TotalSeconds : (rendered + 1) / 30.0;
            rain?.Update(DemoScenes.RainDrops, now, (float)Math.Min(0.1, now - simulated));
            simulated = now;
            frame.Begin(camera, target.Width, target.Height);
            scene.Field?.AddTo(frame);
            foreach (var instance in scene.Instances(animation))
            {
                frame.Add(instance);
            }

            rain?.Submit(frame, DemoScenes.RainDrops, now);
            smoke?.Submit(frame, now);
            frame.Complete();
            stats = renderer.Render(target, frame, clear, window);
        }

        presented += stats.Presented ? 1 : 0;
        if (output is not null && (!interactive || rendered == frames - 1))
        {
            FrameCapture.Save(renderer.ReadPixels(target), FrameCapture.SequencePath(output, rendered));
        }

        rendered++;
    }

    Report(
        new
        {
            scene = scene.Name,
            mode = interactive ? "window" : "offscreen",
            width,
            height,
            frames = rendered,
            presented,
            atlas = new { renderer.Atlas.PageSize, renderer.Atlas.PageCount, renderer.Atlas.ImageCount, renderer.Atlas.TextureBytes },
            effectAtlas = renderer.Effects is { } atlas ? new { atlas.PageSize, atlas.PageCount, atlas.ImageCount, atlas.TextureBytes } : null,
            gpu = device.Diagnostics,
        },
        output is null ? null : Path.Combine(output, "capture.json"));
    return 0;
}

static Vector3 Vector(string text)
{
    var parts = text.Split(',').Select(p => float.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
    return parts.Length == 3 ? new Vector3(parts[0], parts[1], parts[2]) : throw new ArgumentException($"'{text}' is not X,Y,Z");
}

static AudioEngine? TryOpenAudio()
{
    try
    {
        return AudioEngine.OpenDevice();
    }
    catch (MultimediaException exception)
    {
        Console.Error.WriteLine($"audio unavailable: {exception.Message}");
        return null;
    }
}

static float[] Tone(float frequency, float seconds)
{
    var samples = new float[(int)(48000 * seconds)];
    for (var i = 0; i < samples.Length; i++)
    {
        samples[i] = 0.2f * MathF.Sin(2 * MathF.PI * frequency * i / 48000);
    }

    return samples;
}

int AudioSmoke()
{
    using var audio = AudioEngine.OpenDevice();
    using var runtime = SdlRuntime.Initialize(video: false, audio: true);
    var low = audio.LoadPcm(Tone(330, 0.8f), 1, 48000);
    var high = audio.LoadPcm(Tone(495, 0.8f), 1, 48000);
    var first = audio.CreateTrack();
    var second = audio.CreateTrack();
    first.Play(low);
    SDL.Delay(200);
    second.Play(high);
    SDL.Delay(200);
    var firstPosition = first.PositionFrames;
    var secondPosition = second.PositionFrames;
    var overlapping = first.IsPlaying && second.IsPlaying;
    first.Stop();
    var stopped = !first.IsPlaying;
    SDL.Delay(900);
    var finished = !second.IsPlaying;
    var passed = firstPosition > 0 && secondPosition > 0 && overlapping && stopped && finished;
    Report(
        new
        {
            passed,
            driver = audio.DriverName,
            audio.Frequency,
            audio.Channels,
            firstPosition,
            secondPosition,
            overlapping,
            stopped,
            finished,
            note = "The device consumed the samples. Audibility is not measured.",
            versions = NativeVersions.Query(),
        },
        options.GetValueOrDefault("--out"));
    return passed ? 0 : 1;
}

int InputSmoke()
{
    if (!OperatingSystem.IsWindows())
    {
        Console.Error.WriteLine("input-smoke posts Win32 messages and needs Windows");
        return 1;
    }

    using var device = GraphicsDevice.Create(backend);
    using var window = new GameWindow(device, "Engine input smoke", 320, 240);
    var jump = new ButtonAction("jump");
    var fire = new ButtonAction("fire");
    var scroll = new DeltaAction("scroll");
    var resolver = new ActionResolver(new ActionContext("smoke")
        .Bind(jump, Key.Space)
        .Bind(fire, MouseButton.Left)
        .Bind(scroll, DeltaSource.Wheel));
    var state = new InputState();
    var seen = new List<string>();

    void Pump()
    {
        for (var i = 0; i < 10; i++)
        {
            SdlInputSource.Poll(e =>
            {
                seen.Add(e.Kind.ToString());
                state.Apply(e);
                resolver.Handle(e);
            });
            SDL.Delay(10);
        }
    }

    window.TakeFocus();
    Pump();
    var focused = window.HasKeyboardFocus;
    state.BeginFrame();
    resolver.EndFrame();
    seen.Clear();

    var hwnd = window.NativeHandle;
    const uint KeyDownMessage = 0x0100, KeyUpMessage = 0x0101, CharMessage = 0x0102;
    const uint MoveMessage = 0x0200, LeftDown = 0x0201, LeftUp = 0x0202, WheelMessage = 0x020A;

    // A press and release that both arrive before the next poll. lParam carries scancode 0x39.
    Win32.Post(hwnd, KeyDownMessage, 0x20, 0x00390001);
    Win32.Post(hwnd, KeyUpMessage, 0x20, unchecked((nint)0xC0390001));
    Win32.Post(hwnd, MoveMessage, 0, (30 << 16) | 40);
    Win32.Post(hwnd, LeftDown, 1, (30 << 16) | 40);
    Win32.Post(hwnd, LeftUp, 0, (30 << 16) | 40);
    Win32.Post(hwnd, WheelMessage, 120 << 16, 0);
    Pump();
    var actions = resolver.EndFrame();
    var shortKey = actions[jump];
    var shortButton = actions[fire];
    var wheel = actions[scroll];
    var keyPresses = state.PressCount(Key.Space);

    window.StartTextInput();
    Pump();
    resolver.TextEntry = true;
    resolver.EndFrame();
    Win32.Post(hwnd, CharMessage, 'h', 0x00230001);
    Win32.Post(hwnd, CharMessage, 'i', 0x00170001);
    Pump();
    var text = resolver.EndFrame().Text;

    // Focus transitions, made by the window manager rather than by injected events: a second
    // window takes the focus while a key is held, then this one takes it back.
    resolver.TextEntry = false;
    window.StopTextInput();
    Win32.Post(hwnd, KeyDownMessage, 0x20, 0x00390001);
    Pump();
    var heldBefore = resolver.EndFrame()[jump];
    seen.Clear();
    var other = SDL.CreateWindow("Engine input smoke: focus target", 320, 240, 0);
    SDL.RaiseWindow(other);
    Pump();
    var lost = !window.HasKeyboardFocus && seen.Contains(nameof(InputEventKind.FocusLost));
    var onLoss = resolver.EndFrame()[jump];
    seen.Clear();
    window.TakeFocus();
    Pump();
    var regained = window.HasKeyboardFocus && seen.Contains(nameof(InputEventKind.FocusGained));
    var onReturn = resolver.EndFrame()[jump];
    SDL.DestroyWindow(other);
    window.StartTextInput();
    Pump();
    resolver.TextEntry = true;
    resolver.EndFrame();
    Win32.Post(hwnd, CharMessage, 'o', 0x00180001);
    Win32.Post(hwnd, CharMessage, 'k', 0x00250001);
    Pump();
    var textAfterReturn = resolver.EndFrame().Text;
    var focusPassed = lost && regained && textAfterReturn == "ok"
        && heldBefore is { Held: true, Pressed: 1 }
        && onLoss is { Held: false, Pressed: 0, Released: 1 }
        && onReturn is { Held: false, Pressed: 0, Released: 0 };
    var focusResult = focusPassed ? "passed" : focused ? "failed" : "unavailable: no keyboard focus";

    // SDL delivers text only to the window holding keyboard focus, which a locked or
    // background session cannot grant. That is reported as unavailable, never as a pass.
    var keysAndPointer = keyPresses == 1 && shortKey is { Held: false, Pressed: 1, Released: 1 }
        && shortButton is { Held: false, Pressed: 1, Released: 1 } && wheel.Y > 0;
    var textResult = text == "hi" ? "passed" : focused ? "failed" : "unavailable: no keyboard focus";
    var passed = keysAndPointer && textResult == "passed" && focusPassed;
    Report(
        new
        {
            passed,
            keysAndPointer = keysAndPointer ? "passed" : "failed",
            textInput = textResult,
            focusTransitions = focusResult,
            focus = new { lost, regained, heldBefore = heldBefore.Held, releasedOnLoss = onLoss.Released, heldOnReturn = onReturn.Held, textAfterReturn },
            keyboardFocus = focused,
            path = "Win32 PostMessage to the SDL window, through the OS message loop (not physical hardware)",
            video = SDL.GetCurrentVideoDriver(),
            shortKey = new { shortKey.Held, shortKey.Pressed, shortKey.Released },
            shortButton = new { shortButton.Held, shortButton.Pressed, shortButton.Released },
            wheel = wheel.Y,
            text,
            events = seen,
        },
        options.GetValueOrDefault("--out"));
    return passed ? 0 : keysAndPointer && !focused ? 3 : 1;
}

internal static partial class Win32
{
    [LibraryImport("user32", EntryPoint = "PostMessageW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint window, uint message, nint wParam, nint lParam);

    public static void Post(nint window, uint message, nint wParam, nint lParam)
    {
        if (window == 0 || !PostMessage(window, message, wParam, lParam))
        {
            throw new MultimediaException("smoke.post", $"PostMessage({message:x}) failed");
        }
    }
}
