using System.Runtime.InteropServices;
using SDL3;

namespace Engine.Multimedia.Input;

/// <summary>Translates the SDL event union into device events. Requires the events subsystem.</summary>
public static class SdlInputSource
{
    /// <summary>Drains the SDL queue. Call on the thread that owns the window.</summary>
    public static void Poll(Action<InputEvent> sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        while (SDL.PollEvent(out SDL.Event raw))
        {
            if (Translate(in raw) is { } translated)
            {
                sink(translated);
            }
        }
    }

    public static InputEvent? Translate(in SDL.Event raw)
    {
        switch ((SDL.EventType)raw.Type)
        {
            case SDL.EventType.KeyDown:
            case SDL.EventType.KeyUp:
                return new InputEvent(
                    raw.Key.Down ? InputEventKind.KeyDown : InputEventKind.KeyUp,
                    raw.Key.Timestamp)
                {
                    Key = (Key)(int)raw.Key.Scancode,
                    Repeat = raw.Key.Repeat,
                };
            case SDL.EventType.MouseButtonDown:
            case SDL.EventType.MouseButtonUp:
                return new InputEvent(
                    raw.Button.Down ? InputEventKind.ButtonDown : InputEventKind.ButtonUp,
                    raw.Button.Timestamp)
                {
                    Button = (MouseButton)raw.Button.Button,
                    X = raw.Button.X,
                    Y = raw.Button.Y,
                };
            case SDL.EventType.MouseMotion:
                return new InputEvent(InputEventKind.PointerMoved, raw.Motion.Timestamp)
                {
                    X = raw.Motion.X,
                    Y = raw.Motion.Y,
                    DeltaX = raw.Motion.XRel,
                    DeltaY = raw.Motion.YRel,
                };
            case SDL.EventType.MouseWheel:
                // Normalize "natural" scrolling so positive Y always means away from the user.
                var sign = raw.Wheel.Direction == SDL.MouseWheelDirection.Flipped ? -1f : 1f;
                return new InputEvent(InputEventKind.Wheel, raw.Wheel.Timestamp)
                {
                    X = raw.Wheel.MouseX,
                    Y = raw.Wheel.MouseY,
                    DeltaX = raw.Wheel.X * sign,
                    DeltaY = raw.Wheel.Y * sign,
                };
            case SDL.EventType.TextInput:
                return new InputEvent(InputEventKind.Text, raw.Text.Timestamp)
                {
                    Text = Marshal.PtrToStringUTF8(raw.Text.Text) ?? string.Empty,
                };
            case SDL.EventType.WindowFocusGained:
                return new InputEvent(InputEventKind.FocusGained, raw.Window.Timestamp);
            case SDL.EventType.WindowFocusLost:
                return new InputEvent(InputEventKind.FocusLost, raw.Window.Timestamp);
            case SDL.EventType.Quit:
                return new InputEvent(InputEventKind.Quit, raw.Quit.Timestamp);
            default:
                return null;
        }
    }
}
