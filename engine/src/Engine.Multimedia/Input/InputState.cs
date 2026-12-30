using System.Numerics;
using System.Text;

namespace Engine.Multimedia.Input;

/// <summary>
/// Raw device state. Held state persists; transition counts, deltas and text accumulate until
/// <see cref="BeginFrame"/>, so a press and release between two frames is still visible.
/// </summary>
public sealed class InputState
{
    private readonly HashSet<Key> _keys = [];
    private readonly HashSet<MouseButton> _buttons = [];
    private readonly Dictionary<Key, (int Pressed, int Released)> _keyTransitions = [];
    private readonly Dictionary<MouseButton, (int Pressed, int Released)> _buttonTransitions = [];
    private readonly StringBuilder _text = new();

    public bool HasFocus { get; private set; } = true;

    public bool QuitRequested { get; private set; }

    /// <summary>Last reported motion position; button events do not move it.</summary>
    public Vector2 PointerPosition { get; private set; }

    public Vector2 PointerDelta { get; private set; }

    public Vector2 WheelDelta { get; private set; }

    public string Text => _text.ToString();

    public bool IsDown(Key key) => _keys.Contains(key);

    public bool IsDown(MouseButton button) => _buttons.Contains(button);

    public int PressCount(Key key) => _keyTransitions.GetValueOrDefault(key).Pressed;

    public int ReleaseCount(Key key) => _keyTransitions.GetValueOrDefault(key).Released;

    public int PressCount(MouseButton button) => _buttonTransitions.GetValueOrDefault(button).Pressed;

    public int ReleaseCount(MouseButton button) => _buttonTransitions.GetValueOrDefault(button).Released;

    public void BeginFrame()
    {
        _keyTransitions.Clear();
        _buttonTransitions.Clear();
        _text.Clear();
        PointerDelta = default;
        WheelDelta = default;
    }

    public void Apply(in InputEvent input)
    {
        switch (input.Kind)
        {
            case InputEventKind.KeyDown:
                if (_keys.Add(input.Key))
                {
                    Count(_keyTransitions, input.Key, 1, 0);
                }

                break;
            case InputEventKind.KeyUp:
                if (_keys.Remove(input.Key))
                {
                    Count(_keyTransitions, input.Key, 0, 1);
                }

                break;
            case InputEventKind.ButtonDown:
                if (_buttons.Add(input.Button))
                {
                    Count(_buttonTransitions, input.Button, 1, 0);
                }

                break;
            case InputEventKind.ButtonUp:
                if (_buttons.Remove(input.Button))
                {
                    Count(_buttonTransitions, input.Button, 0, 1);
                }

                break;
            case InputEventKind.PointerMoved:
                PointerPosition = new Vector2(input.X, input.Y);
                PointerDelta += new Vector2(input.DeltaX, input.DeltaY);
                break;
            case InputEventKind.Wheel:
                WheelDelta += new Vector2(input.DeltaX, input.DeltaY);
                break;
            case InputEventKind.Text:
                _text.Append(input.Text);
                break;
            case InputEventKind.FocusGained:
                HasFocus = true;
                break;
            case InputEventKind.FocusLost:
                // The matching releases may never arrive, so release everything now.
                HasFocus = false;
                foreach (var key in _keys)
                {
                    Count(_keyTransitions, key, 0, 1);
                }

                foreach (var button in _buttons)
                {
                    Count(_buttonTransitions, button, 0, 1);
                }

                _keys.Clear();
                _buttons.Clear();
                break;
            case InputEventKind.Quit:
                QuitRequested = true;
                break;
        }
    }

    private static void Count<T>(Dictionary<T, (int Pressed, int Released)> map, T key, int pressed, int released)
        where T : notnull
    {
        var current = map.GetValueOrDefault(key);
        map[key] = (current.Pressed + pressed, current.Released + released);
    }
}
