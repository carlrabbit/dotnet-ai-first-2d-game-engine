namespace Engine.Multimedia.Input;

/// <summary>Physical key positions; values are SDL scancodes (USB HID usage).</summary>
public enum Key
{
    Unknown = 0,
    A = 4, B = 5, C = 6, D = 7, E = 8, F = 9, G = 10, H = 11, I = 12, J = 13, K = 14, L = 15, M = 16,
    N = 17, O = 18, P = 19, Q = 20, R = 21, S = 22, T = 23, U = 24, V = 25, W = 26, X = 27, Y = 28, Z = 29,
    D1 = 30, D2 = 31, D3 = 32, D4 = 33, D5 = 34, D6 = 35, D7 = 36, D8 = 37, D9 = 38, D0 = 39,
    Enter = 40, Escape = 41, Backspace = 42, Tab = 43, Space = 44,
    Right = 79, Left = 80, Down = 81, Up = 82,
    LeftControl = 224, LeftShift = 225, LeftAlt = 226, RightControl = 228, RightShift = 229, RightAlt = 230,
}

public enum MouseButton
{
    None = 0,
    Left = 1,
    Middle = 2,
    Right = 3,
    X1 = 4,
    X2 = 5,
}

public enum InputEventKind
{
    KeyDown,
    KeyUp,
    ButtonDown,
    ButtonUp,
    PointerMoved,
    Wheel,
    Text,
    FocusGained,
    FocusLost,
    Quit,
}

/// <summary>
/// A device event independent of SDL. <see cref="TimestampNs"/> is the OS event clock (SDL ticks);
/// it is neither presentation nor simulation time.
/// </summary>
public readonly record struct InputEvent(InputEventKind Kind, ulong TimestampNs = 0)
{
    public Key Key { get; init; }

    public MouseButton Button { get; init; }

    public float X { get; init; }

    public float Y { get; init; }

    public float DeltaX { get; init; }

    public float DeltaY { get; init; }

    public string? Text { get; init; }

    public bool Repeat { get; init; }

    public static InputEvent KeyDown(Key key, bool repeat = false) => new(InputEventKind.KeyDown) { Key = key, Repeat = repeat };

    public static InputEvent KeyUp(Key key) => new(InputEventKind.KeyUp) { Key = key };

    public static InputEvent ButtonDown(MouseButton button) => new(InputEventKind.ButtonDown) { Button = button };

    public static InputEvent ButtonUp(MouseButton button) => new(InputEventKind.ButtonUp) { Button = button };

    public static InputEvent PointerMoved(float x, float y, float deltaX, float deltaY) =>
        new(InputEventKind.PointerMoved) { X = x, Y = y, DeltaX = deltaX, DeltaY = deltaY };

    public static InputEvent Wheel(float deltaX, float deltaY) => new(InputEventKind.Wheel) { DeltaX = deltaX, DeltaY = deltaY };

    public static InputEvent TextEntered(string text) => new(InputEventKind.Text) { Text = text };

    public static InputEvent FocusGained() => new(InputEventKind.FocusGained);

    public static InputEvent FocusLost() => new(InputEventKind.FocusLost);
}
