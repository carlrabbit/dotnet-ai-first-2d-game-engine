using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Engine.Multimedia.Input;
using Engine.Multimedia.Native;
using SDL3;

namespace Engine.Multimedia.Tests;

public sealed class InputTests
{
    private static readonly ButtonAction Jump = new("jump");
    private static readonly ButtonAction Fire = new("fire");
    private static readonly AxisAction Move = new("move");
    private static readonly DeltaAction Look = new("look");
    private static readonly DeltaAction Zoom = new("zoom");

    private static ActionResolver Resolver() => new(
        new ActionContext("play")
            .Bind(Jump, Key.Space, Key.W)
            .Bind(Fire, MouseButton.Left)
            .Bind(Move, Key.A, Key.D)
            .Bind(Look, DeltaSource.PointerMotion)
            .Bind(Zoom, DeltaSource.Wheel),
        new ActionContext("menu").Bind(Jump, Key.Enter));

    private static void Send(ActionResolver resolver, params InputEvent[] events)
    {
        foreach (var e in events)
        {
            resolver.Handle(e);
        }
    }

    [Test]
    public async Task APressAndReleaseBetweenFramesIsKept()
    {
        var resolver = Resolver();
        var state = new InputState();
        InputEvent[] events = [InputEvent.KeyDown(Key.Space), InputEvent.KeyUp(Key.Space)];
        Send(resolver, events);
        foreach (var e in events)
        {
            state.Apply(e);
        }

        var frame = resolver.EndFrame();

        await Assert.That(frame[Jump]).IsEqualTo(new ButtonState(false, 1, 1));
        await Assert.That(state.PressCount(Key.Space)).IsEqualTo(1);
        await Assert.That(state.IsDown(Key.Space)).IsFalse();
        await Assert.That(resolver.EndFrame()[Jump]).IsEqualTo(new ButtonState(false, 0, 0));
    }

    [Test]
    public async Task HeldStateRepeatsMultipleBindingsAxesAndDeltas()
    {
        var resolver = Resolver();
        Send(resolver, InputEvent.KeyDown(Key.Space), InputEvent.KeyDown(Key.D), InputEvent.PointerMoved(1, 1, 3, -2),
            InputEvent.PointerMoved(2, 2, 1, 1), InputEvent.Wheel(0, 1), InputEvent.Wheel(0, 2));
        var first = resolver.EndFrame();
        Send(resolver, InputEvent.KeyDown(Key.Space, repeat: true), InputEvent.KeyDown(Key.W), InputEvent.KeyUp(Key.Space));
        var second = resolver.EndFrame();
        Send(resolver, InputEvent.KeyUp(Key.W), InputEvent.KeyDown(Key.A));
        var third = resolver.EndFrame();

        await Assert.That(first[Jump]).IsEqualTo(new ButtonState(true, 1, 0));
        await Assert.That(first[Move]).IsEqualTo(1f);
        await Assert.That(first[Look]).IsEqualTo(new Vector2(4, -1));
        await Assert.That(first[Zoom]).IsEqualTo(new Vector2(0, 3));
        await Assert.That(second[Jump]).IsEqualTo(new ButtonState(true, 0, 0));
        await Assert.That(second[Look]).IsEqualTo(Vector2.Zero);
        await Assert.That(third[Jump]).IsEqualTo(new ButtonState(false, 0, 1));
        await Assert.That(third[Move]).IsEqualTo(0f);
    }

    [Test]
    public async Task FocusLossAndContextSwitchReleaseEverything()
    {
        var resolver = Resolver();
        Send(resolver, InputEvent.KeyDown(Key.Space), InputEvent.ButtonDown(MouseButton.Left), InputEvent.KeyDown(Key.D));
        resolver.EndFrame();
        resolver.Handle(InputEvent.FocusLost());
        var lost = resolver.EndFrame();
        resolver.Handle(InputEvent.KeyDown(Key.Space));
        resolver.EndFrame();
        resolver.Switch("menu");
        var switched = resolver.EndFrame();
        Send(resolver, InputEvent.KeyDown(Key.Space), InputEvent.KeyDown(Key.Enter));
        var menu = resolver.EndFrame();

        await Assert.That(lost[Jump]).IsEqualTo(new ButtonState(false, 0, 1));
        await Assert.That(lost[Fire]).IsEqualTo(new ButtonState(false, 0, 1));
        await Assert.That(lost[Move]).IsEqualTo(0f);
        await Assert.That(switched[Jump]).IsEqualTo(new ButtonState(false, 0, 1));
        await Assert.That(menu.Context).IsEqualTo("menu");
        await Assert.That(menu[Jump]).IsEqualTo(new ButtonState(true, 1, 0));
    }

    [Test]
    public async Task UndeliveredPressesDeltasAndTextNeverCrossIntoTheNewContext()
    {
        var resolver = new ActionResolver(
            new ActionContext("play").Bind(Jump, Key.Space).Bind(Look, DeltaSource.PointerMotion).Bind(Zoom, DeltaSource.Wheel),
            new ActionContext("menu").Bind(Jump, Key.Space).Bind(Look, DeltaSource.PointerMotion).Bind(Zoom, DeltaSource.Wheel));
        resolver.TextEntry = true;
        resolver.TextEntry = false;
        Send(resolver, InputEvent.KeyDown(Key.Space), InputEvent.KeyUp(Key.Space), InputEvent.PointerMoved(0, 0, 5, 5), InputEvent.Wheel(0, 2));
        resolver.TextEntry = true;
        resolver.Handle(InputEvent.TextEntered("old"));
        resolver.AddDelta(Look, Vector2.One);
        resolver.Switch("menu");
        var frame = resolver.EndFrame();
        resolver.Handle(InputEvent.PointerMoved(0, 0, 1, 2));
        var next = resolver.EndFrame();

        await Assert.That(frame[Jump]).IsEqualTo(default(ButtonState));
        await Assert.That(frame[Look]).IsEqualTo(Vector2.Zero);
        await Assert.That(frame[Zoom]).IsEqualTo(Vector2.Zero);
        await Assert.That(frame.Text).IsEqualTo(string.Empty);
        await Assert.That(next[Look]).IsEqualTo(new Vector2(1, 2));
    }

    [Test]
    public async Task ADeliveredHoldIsOwedExactlyOneReleaseAcrossSwitches()
    {
        var resolver = Resolver();
        resolver.Handle(InputEvent.KeyDown(Key.Space));
        resolver.EndFrame();
        resolver.Switch("menu");
        resolver.Switch("play");
        var frame = resolver.EndFrame();
        resolver.Handle(InputEvent.KeyUp(Key.Space));
        var after = resolver.EndFrame();

        await Assert.That(frame[Jump]).IsEqualTo(new ButtonState(false, 0, 1));
        await Assert.That(after[Jump]).IsEqualTo(default(ButtonState));
    }

    [Test]
    public async Task ActivatingCaptureReleasesHeldControlsOfThatClassOnly()
    {
        var resolver = Resolver();
        Send(resolver, InputEvent.KeyDown(Key.Space), InputEvent.KeyDown(Key.D), InputEvent.ButtonDown(MouseButton.Left));
        resolver.EndFrame();
        resolver.Capture = UiCapture.Pointer;
        var pointer = resolver.EndFrame();
        resolver.Capture = UiCapture.Keyboard | UiCapture.Pointer;
        var both = resolver.EndFrame();
        resolver.Capture = UiCapture.None;
        resolver.Handle(InputEvent.KeyDown(Key.Space, repeat: true));
        var returned = resolver.EndFrame();
        Send(resolver, InputEvent.KeyUp(Key.Space), InputEvent.KeyDown(Key.Space));
        var again = resolver.EndFrame();

        await Assert.That(pointer[Fire]).IsEqualTo(new ButtonState(false, 0, 1));
        await Assert.That(pointer[Jump]).IsEqualTo(new ButtonState(true, 0, 0));
        await Assert.That(pointer[Move]).IsEqualTo(1f);
        await Assert.That(both[Jump]).IsEqualTo(new ButtonState(false, 0, 1));
        await Assert.That(both[Move]).IsEqualTo(0f);
        await Assert.That(returned[Jump]).IsEqualTo(default(ButtonState));
        await Assert.That(again[Jump]).IsEqualTo(new ButtonState(true, 1, 0));
    }

    [Test]
    public async Task ActivatingTextEntryReleasesHeldKeysButNotPointerOrSemanticInput()
    {
        var resolver = Resolver();
        Send(resolver, InputEvent.KeyDown(Key.D), InputEvent.KeyDown(Key.Space), InputEvent.ButtonDown(MouseButton.Left));
        resolver.Press(new ButtonAction("auto"));
        resolver.EndFrame();
        resolver.TextEntry = true;
        var typing = resolver.EndFrame();
        resolver.TextEntry = false;
        var done = resolver.EndFrame();

        await Assert.That(typing[Jump]).IsEqualTo(new ButtonState(false, 0, 1));
        await Assert.That(typing[Move]).IsEqualTo(0f);
        await Assert.That(typing[Fire]).IsEqualTo(new ButtonState(true, 0, 0));
        await Assert.That(typing[new ButtonAction("auto")].Held).IsTrue();
        await Assert.That(done[Jump]).IsEqualTo(default(ButtonState));
        await Assert.That(done[Move]).IsEqualTo(0f);
    }

    [Test]
    public async Task FocusLossReleasesOnceAndAControlStillDownDoesNotReturn()
    {
        var resolver = Resolver();
        resolver.Handle(InputEvent.KeyDown(Key.Space));
        resolver.EndFrame();
        Send(resolver, InputEvent.FocusLost(), InputEvent.FocusGained(), InputEvent.KeyDown(Key.Space, repeat: true));
        var regained = resolver.EndFrame();
        resolver.Handle(InputEvent.KeyUp(Key.Space));

        await Assert.That(regained[Jump]).IsEqualTo(new ButtonState(false, 0, 1));
        await Assert.That(resolver.EndFrame()[Jump]).IsEqualTo(default(ButtonState));
    }

    [Test]
    public async Task UiConsumptionAndTextEntryKeepInputAwayFromActionsButNeverStickReleases()
    {
        var resolver = Resolver();
        resolver.Handle(InputEvent.KeyDown(Key.Space));
        resolver.Capture = UiCapture.Keyboard | UiCapture.Pointer;
        Send(resolver, InputEvent.KeyUp(Key.Space), InputEvent.KeyDown(Key.W), InputEvent.ButtonDown(MouseButton.Left), InputEvent.Wheel(0, 1));
        var captured = resolver.EndFrame();
        resolver.Capture = UiCapture.None;
        resolver.TextEntry = true;
        Send(resolver, InputEvent.KeyDown(Key.Space), InputEvent.TextEntered("héllo "), InputEvent.TextEntered("w"));
        var typing = resolver.EndFrame();

        await Assert.That(captured[Jump]).IsEqualTo(new ButtonState(false, 1, 1));
        await Assert.That(captured[Fire]).IsEqualTo(default(ButtonState));
        await Assert.That(captured[Zoom]).IsEqualTo(Vector2.Zero);
        await Assert.That(typing[Jump]).IsEqualTo(default(ButtonState));
        await Assert.That(typing.Text).IsEqualTo("héllo w");
    }

    [Test]
    public async Task SemanticInputNeedsNoEmulatedHardware()
    {
        var resolver = Resolver();
        resolver.Press(Jump);
        resolver.Release(Jump);
        resolver.Press(Fire);
        resolver.SetAxis(Move, -2);
        resolver.AddDelta(Look, new Vector2(5, 6));
        var frame = resolver.EndFrame();

        await Assert.That(frame[Jump]).IsEqualTo(new ButtonState(false, 1, 1));
        await Assert.That(frame[Fire]).IsEqualTo(new ButtonState(true, 1, 0));
        await Assert.That(frame[Move]).IsEqualTo(-1f);
        await Assert.That(frame[Look]).IsEqualTo(new Vector2(5, 6));
    }

    [Test]
    [NotInParallel("native")]
    public async Task SdlEventUnionRoundTripsThroughTheNativeQueue()
    {
        var translated = new List<InputEvent>();
        using (SdlRuntime.Initialize(video: false, audio: false))
        {
            SDL.FlushEvents((uint)0, uint.MaxValue);
            var key = new SDL.Event { Key = new SDL.KeyboardEvent { Type = SDL.EventType.KeyDown, Timestamp = 111, Scancode = SDL.Scancode.Space, Down = true } };
            var button = new SDL.Event { Button = new SDL.MouseButtonEvent { Type = SDL.EventType.MouseButtonUp, Button = 3, X = 4, Y = 5 } };
            var motion = new SDL.Event { Motion = new SDL.MouseMotionEvent { Type = SDL.EventType.MouseMotion, X = 1, Y = 2, XRel = 3, YRel = 4 } };
            var wheel = new SDL.Event { Wheel = new SDL.MouseWheelEvent { Type = SDL.EventType.MouseWheel, X = 1, Y = 2, Direction = SDL.MouseWheelDirection.Flipped } };
            var focus = new SDL.Event { Window = new SDL.WindowEvent { Type = SDL.EventType.WindowFocusLost } };
            var utf8 = Marshal.StringToCoTaskMemUTF8("grüß");
            var text = new SDL.Event { Text = new SDL.TextInputEvent { Type = SDL.EventType.TextInput, Text = utf8 } };
            foreach (var raw in new[] { key, button, motion, wheel, focus, text })
            {
                var copy = raw;
                SDL.PushEvent(ref copy);
            }

            SdlInputSource.Poll(translated.Add);
            Marshal.FreeCoTaskMem(utf8);
        }

        var down = translated.Single(e => e.Kind == InputEventKind.KeyDown);
        var up = translated.Single(e => e.Kind == InputEventKind.ButtonUp);
        var moved = translated.Single(e => e.Kind == InputEventKind.PointerMoved);
        var scrolled = translated.Single(e => e.Kind == InputEventKind.Wheel);

        await Assert.That(Unsafe.SizeOf<SDL.Event>()).IsEqualTo(128);
        await Assert.That((down.Key, down.TimestampNs, down.Repeat)).IsEqualTo((Key.Space, 111UL, false));
        await Assert.That((up.Button, up.X, up.Y)).IsEqualTo((MouseButton.Right, 4f, 5f));
        await Assert.That((moved.DeltaX, moved.DeltaY)).IsEqualTo((3f, 4f));
        await Assert.That((scrolled.DeltaX, scrolled.DeltaY)).IsEqualTo((-1f, -2f));
        await Assert.That(translated.Any(e => e.Kind == InputEventKind.FocusLost)).IsTrue();
        await Assert.That(translated.Single(e => e.Kind == InputEventKind.Text).Text).IsEqualTo("grüß");
    }
}
