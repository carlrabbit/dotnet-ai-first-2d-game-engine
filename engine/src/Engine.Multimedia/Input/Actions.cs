using System.Numerics;

namespace Engine.Multimedia.Input;

/// <summary>Typed action identities. Games define what they mean.</summary>
public readonly record struct ButtonAction(string Name);

public readonly record struct AxisAction(string Name);

public readonly record struct DeltaAction(string Name);

public enum DeltaSource
{
    PointerMotion,
    Wheel,
}

/// <summary>A physical control: exactly one of a key or a mouse button.</summary>
public readonly record struct Control(Key Key, MouseButton Button)
{
    public static implicit operator Control(Key key) => new(key, MouseButton.None);

    public static implicit operator Control(MouseButton button) => new(Key.Unknown, button);

    public bool IsPointer => Button != MouseButton.None;
}

/// <summary>The bindings of one context (gameplay, menu, ...). Rebinding replaces previous controls.</summary>
public sealed class ActionContext(string name)
{
    internal Dictionary<ButtonAction, Control[]> Buttons { get; } = [];

    internal Dictionary<AxisAction, (Control Negative, Control Positive)> Axes { get; } = [];

    internal Dictionary<DeltaAction, DeltaSource> Deltas { get; } = [];

    public string Name { get; } = name;

    public ActionContext Bind(ButtonAction action, params Control[] controls)
    {
        Buttons[action] = [.. controls];
        return this;
    }

    public ActionContext Bind(AxisAction action, Control negative, Control positive)
    {
        Axes[action] = (negative, positive);
        return this;
    }

    public ActionContext Bind(DeltaAction action, DeltaSource source)
    {
        Deltas[action] = source;
        return this;
    }
}

public readonly record struct ButtonState(bool Held, int Pressed, int Released);

/// <summary>Which device classes a UI has consumed; consumed presses never reach actions.</summary>
[Flags]
public enum UiCapture
{
    None = 0,
    Keyboard = 1,
    Pointer = 2,
}

public sealed class ActionFrame
{
    private readonly Dictionary<ButtonAction, ButtonState> _buttons;
    private readonly Dictionary<AxisAction, float> _axes;
    private readonly Dictionary<DeltaAction, Vector2> _deltas;

    internal ActionFrame(
        string context,
        Dictionary<ButtonAction, ButtonState> buttons,
        Dictionary<AxisAction, float> axes,
        Dictionary<DeltaAction, Vector2> deltas,
        string text)
    {
        Context = context;
        _buttons = buttons;
        _axes = axes;
        _deltas = deltas;
        Text = text;
    }

    public string Context { get; }

    /// <summary>Text entered while text capture was on; never interpreted as actions.</summary>
    public string Text { get; }

    public ButtonState this[ButtonAction action] => _buttons.GetValueOrDefault(action);

    public float this[AxisAction action] => _axes.GetValueOrDefault(action);

    public Vector2 this[DeltaAction action] => _deltas.GetValueOrDefault(action);
}

/// <summary>
/// Maps device events (in order) to actions, and accepts semantic input directly so automated
/// players use capabilities rather than emulated hardware.
/// </summary>
public sealed class ActionResolver
{
    private readonly Dictionary<string, ActionContext> _contexts;
    private readonly HashSet<Control> _held = [];
    private readonly HashSet<ButtonAction> _semanticHeld = [];
    private readonly Dictionary<AxisAction, float> _semanticAxes = [];
    private readonly HashSet<ButtonAction> _active = [];

    // Actions the last delivered frame reported as held; the only ones owed a release after a switch.
    private readonly HashSet<ButtonAction> _reportedHeld = [];
    private readonly Dictionary<ButtonAction, (int Pressed, int Released)> _transitions = [];
    private Dictionary<DeltaAction, Vector2> _deltas = [];
    private string _text = string.Empty;
    private ActionContext _context;
    private UiCapture _capture;
    private bool _textEntry;

    public ActionResolver(params ActionContext[] contexts)
    {
        ArgumentNullException.ThrowIfNull(contexts);
        if (contexts.Length == 0)
        {
            throw new ArgumentException("at least one context is required", nameof(contexts));
        }

        _contexts = contexts.ToDictionary(c => c.Name, StringComparer.Ordinal);
        _context = contexts[0];
    }

    public string Context => _context.Name;

    /// <summary>
    /// Taking a device class releases the controls of that class that are already held. Giving it
    /// back restores nothing: a control still down must be pressed again.
    /// </summary>
    public UiCapture Capture
    {
        get => _capture;
        set
        {
            _capture = value;
            ReleaseConsumed();
        }
    }

    /// <summary>
    /// While true, key presses are text entry and do not trigger actions. Turning it on releases
    /// held keys; mouse buttons and pointer deltas are unaffected.
    /// </summary>
    public bool TextEntry
    {
        get => _textEntry;
        set
        {
            _textEntry = value;
            ReleaseConsumed();
        }
    }

    /// <summary>
    /// Switching releases every control and discards everything not yet delivered: press counts,
    /// deltas and text never cross into the new context. The next frame reports one release for
    /// each action the previous frame showed as held.
    /// </summary>
    public void Switch(string context)
    {
        var next = _contexts.TryGetValue(context, out var found)
            ? found
            : throw new ArgumentException($"unknown context '{context}'", nameof(context));
        if (ReferenceEquals(next, _context))
        {
            return;
        }

        ReleaseAll();
        _transitions.Clear();
        foreach (var action in _reportedHeld)
        {
            _transitions[action] = (0, 1);
        }

        _deltas = [];
        _text = string.Empty;
        _context = next;
    }

    public void Handle(in InputEvent input)
    {
        switch (input.Kind)
        {
            case InputEventKind.KeyDown:
                if (!input.Repeat && !Capture.HasFlag(UiCapture.Keyboard) && !TextEntry)
                {
                    Down(input.Key);
                }

                break;
            case InputEventKind.KeyUp:
                // Releases are never consumed, so nothing can stick.
                Up(input.Key);
                break;
            case InputEventKind.ButtonDown:
                if (!Capture.HasFlag(UiCapture.Pointer))
                {
                    Down(input.Button);
                }

                break;
            case InputEventKind.ButtonUp:
                Up(input.Button);
                break;
            case InputEventKind.PointerMoved:
                Accumulate(DeltaSource.PointerMotion, new Vector2(input.DeltaX, input.DeltaY));
                break;
            case InputEventKind.Wheel:
                Accumulate(DeltaSource.Wheel, new Vector2(input.DeltaX, input.DeltaY));
                break;
            case InputEventKind.Text:
                if (TextEntry)
                {
                    _text += input.Text;
                }

                break;
            case InputEventKind.FocusLost:
                ReleaseAll();
                break;
        }
    }

    public void Press(ButtonAction action)
    {
        _semanticHeld.Add(action);
        Refresh(action);
    }

    public void Release(ButtonAction action)
    {
        _semanticHeld.Remove(action);
        Refresh(action);
    }

    public void SetAxis(AxisAction action, float value) => _semanticAxes[action] = Math.Clamp(value, -1f, 1f);

    public void AddDelta(DeltaAction action, Vector2 delta) => _deltas[action] = _deltas.GetValueOrDefault(action) + delta;

    /// <summary>Returns the actions since the previous call and starts a new frame.</summary>
    public ActionFrame EndFrame()
    {
        var buttons = _context.Buttons.Keys.Concat(_semanticHeld).Concat(_transitions.Keys).Distinct()
            .ToDictionary(a => a, a =>
            {
                var t = _transitions.GetValueOrDefault(a);
                return new ButtonState(_active.Contains(a), t.Pressed, t.Released);
            });
        var axes = _context.Axes.ToDictionary(p => p.Key, p =>
            (_held.Contains(p.Value.Positive) ? 1f : 0f) - (_held.Contains(p.Value.Negative) ? 1f : 0f));
        foreach (var (action, value) in _semanticAxes)
        {
            axes[action] = value;
        }

        var frame = new ActionFrame(_context.Name, buttons, axes, _deltas, _text);
        _reportedHeld.Clear();
        _reportedHeld.UnionWith(_active);
        _transitions.Clear();
        _deltas = [];
        _text = string.Empty;
        return frame;
    }

    private void Down(Control control)
    {
        if (_held.Add(control))
        {
            RefreshBound(control);
        }
    }

    private void Up(Control control)
    {
        if (_held.Remove(control))
        {
            RefreshBound(control);
        }
    }

    private void RefreshBound(Control control)
    {
        foreach (var (action, controls) in _context.Buttons)
        {
            if (controls.Contains(control))
            {
                Refresh(action);
            }
        }
    }

    private void Refresh(ButtonAction action)
    {
        var held = _semanticHeld.Contains(action)
            || (_context.Buttons.TryGetValue(action, out var controls) && controls.Any(_held.Contains));
        if (held && _active.Add(action))
        {
            var t = _transitions.GetValueOrDefault(action);
            _transitions[action] = (t.Pressed + 1, t.Released);
        }
        else if (!held && _active.Remove(action))
        {
            var t = _transitions.GetValueOrDefault(action);
            _transitions[action] = (t.Pressed, t.Released + 1);
        }
    }

    private void ReleaseConsumed()
    {
        var released = _held.RemoveWhere(control => control.IsPointer
            ? Capture.HasFlag(UiCapture.Pointer)
            : Capture.HasFlag(UiCapture.Keyboard) || TextEntry);
        if (released > 0)
        {
            foreach (var action in _active.ToArray())
            {
                Refresh(action);
            }
        }
    }

    private void ReleaseAll()
    {
        _held.Clear();
        _semanticHeld.Clear();
        _semanticAxes.Clear();
        foreach (var action in _active.ToArray())
        {
            Refresh(action);
        }
    }

    private void Accumulate(DeltaSource source, Vector2 delta)
    {
        if (Capture.HasFlag(UiCapture.Pointer))
        {
            return;
        }

        foreach (var (action, bound) in _context.Deltas)
        {
            if (bound == source)
            {
                AddDelta(action, delta);
            }
        }
    }
}
