using System.Numerics;
using Content.Client.Viewport;
using Robust.Client.Input;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.CustomControls;
using Robust.Shared.Input;
using Robust.Shared.Map;

namespace Content.Client._Starlight.FirstPerson;

/// <summary>
/// Invisible control covering the whole window while the mouse is captured.
/// </summary>
/// <remarks>
/// The operating system's cursor is hidden but its position keeps drifting, so without this mouse clicks would land on
/// whatever HUD element happens to be under it.
/// </remarks>
public sealed class FirstPersonCaptureControl : Control, IViewportControl
{
    private readonly IInputManager _input;

    /// <summary>The viewport that input is passed on to.</summary>
    public ScalingViewport? Target;

    public event Action<Vector2>? OnLook;
    public event Action? OnUse;

    public FirstPersonCaptureControl(IInputManager input)
    {
        _input = input;
        MouseFilter = MouseFilterMode.Stop;
    }

    protected override void MouseMove(GUIMouseMoveEventArgs args)
    {
        base.MouseMove(args);
        OnLook?.Invoke(args.Relative * UIScale);
    }

    protected override void KeyBindDown(GUIBoundKeyEventArgs args)
    {
        base.KeyBindDown(args);

        if (args.Function == EngineKeyFunctions.Use)
            OnUse?.Invoke();

        if (!args.Handled && Target != null)
            _input.ViewportKeyEvent(Target, args);
    }

    protected override void KeyBindUp(GUIBoundKeyEventArgs args)
    {
        base.KeyBindUp(args);

        if (!args.Handled && Target != null)
            _input.ViewportKeyEvent(Target, args);
    }

    public MapCoordinates ScreenToMap(Vector2 coords) => Target?.ScreenToMap(coords) ?? default;
    public MapCoordinates PixelToMap(Vector2 point) => Target?.PixelToMap(point) ?? default;
    public Vector2 WorldToScreen(Vector2 map) => Target?.WorldToScreen(map) ?? default;
    public Matrix3x2 GetWorldToScreenMatrix() => Target?.GetWorldToScreenMatrix() ?? Matrix3x2.Identity;
    public Matrix3x2 GetLocalToScreenMatrix() => Target?.GetLocalToScreenMatrix() ?? Matrix3x2.Identity;
}
