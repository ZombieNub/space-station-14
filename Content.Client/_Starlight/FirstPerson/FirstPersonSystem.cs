using System.Numerics;
using Content.Client.Clickable;
using Content.Client.Examine;
using Content.Client.Gameplay;
using Content.Client.Viewport;
using Content.Shared._Starlight.CCVar;
using Content.Shared._Starlight.FirstPerson;
using Content.Shared._Starlight.Input;
using Content.Shared.CCVar;
using Content.Shared.Eye.Blinding.Components;
using Content.Shared.Movement.Components;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Client.State;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Configuration;
using Robust.Shared.Input;
using Robust.Shared.Input.Binding;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Client._Starlight.FirstPerson;

/// <summary>
/// DOOM-style first-person replacement for the main viewport.
/// </summary>
/// <remarks>
/// <see cref="ScalingViewport"/> hands drawing and all screen-to-world conversion over to this system while it is
/// active. This part handles the camera and the mouse.
/// </remarks>
public sealed partial class FirstPersonSystem : EntitySystem
{
    private const float MaxSlope = 1.2f;
    private const float RadiansPerPixel = 0.0025f;

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IStateManager _state = default!;
    [Dependency] private IUserInterfaceManager _ui = default!;
    [Dependency] private ClickableSystem _clickable = default!;
    [Dependency] private ExamineSystem _examine = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private bool _enabled;
    private bool _rotationLocked;
    private float _fov;
    private float _sensitivity;
    private int _columnWidth;

    private FirstPersonCaptureControl? _capture;
    private ScalingViewport? _viewport;
    private bool _captured;
    private PopupContainer? _tooltips;

    // IClydeWindow.IsFocused stays false until the first focus change if the window got focused while it was opening.
    private bool _focusLost;

    // Whether the player, or a window opening, asked for the cursor.
    private bool _cursorFree;
    private bool _freedByWindow;
    private int _openWindows;

    // Camera angle relative to _yawBase, which is the grid or map that movement is measured against.
    private Angle _yaw;
    private EntityUid? _yawBase;
    private Angle _yawBaseRotation;
    private float _slope;
    private bool _restoreRotation;

    /// <summary>
    /// Whether the main viewport is currently drawn in first person.
    /// </summary>
    public bool Active { get; private set; }

    public override void Initialize()
    {
        base.Initialize();

        UpdatesOutsidePrediction = true;

        Subs.CVar(_cfg, StarlightCCVars.FirstPerson, value => _enabled = value, true);
        Subs.CVar(_cfg, StarlightCCVars.FirstPersonFov, value => _fov = value, true);
        Subs.CVar(_cfg, StarlightCCVars.FirstPersonSensitivity, value => _sensitivity = value, true);
        Subs.CVar(_cfg, StarlightCCVars.FirstPersonColumnWidth, value => _columnWidth = Math.Clamp(value, 1, 32), true);
        Subs.CVar(_cfg, CCVars.CameraRotationLocked, value => _rotationLocked = value, true);

        _clyde.OnWindowFocused += OnWindowFocused;

        CommandBinds.Builder
            .Bind(CMKeyFunctions.SLToggleFirstPerson,
                InputCmdHandler.FromDelegate(_ => _cfg.SetCVar(StarlightCCVars.FirstPerson, !_enabled)))
            .Bind(CMKeyFunctions.SLFirstPersonFreeCursor,
                InputCmdHandler.FromDelegate(_ => SetCursorFree(_captured)))
            .Register<FirstPersonSystem>();
    }

    public override void Shutdown()
    {
        base.Shutdown();

        _clyde.OnWindowFocused -= OnWindowFocused;
        CommandBinds.Unregister<FirstPersonSystem>();
        Deactivate();
        _capture?.Orphan();
        _capture = null;
        _tooltips?.Orphan();
        _tooltips = null;
        DisposeGraphics();
    }

    private void OnWindowFocused(WindowFocusedEventArgs args)
    {
        if (args.Window == _clyde.MainWindow)
            _focusLost = !args.Focused;
    }

    /// <summary>
    /// Whether this system is in charge of a viewport.
    /// </summary>
    public bool Controls(ScalingViewport viewport)
        => Active && _viewport == viewport;

    /// <summary>
    /// Clicking the world while the cursor is free captures it again.
    /// </summary>
    /// <returns>True if the click was used up.</returns>
    public bool TryRecapture(BoundKeyFunction function)
    {
        if (_captured || function != EngineKeyFunctions.UIClick && function != EngineKeyFunctions.Use)
            return false;

        SetCursorFree(false);
        return true;
    }

    /// <summary>
    /// Where to put tooltips that must not release the mouse. Null while the cursor is free.
    /// </summary>
    public PopupContainer? TooltipRoot => _captured ? _tooltips : null;

    private void SetCursorFree(bool free)
    {
        if (!Active)
            return;

        _cursorFree = free;
        _freedByWindow = false;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        // The server decides which way "forward" is, so it has to be told where we are looking.
        if (!Active && !_restoreRotation
            || _rotationLocked
            || !_timing.IsFirstTimePredicted
            || !TryComp(_player.LocalEntity, out InputMoverComponent? mover))
            return;

        var yaw = _yaw;
        if (!Active)
        {
            // The top-down view only knows right angles.
            _restoreRotation = false;
            yaw = mover.RelativeRotation.RoundToCardinalAngle();
        }

        if (Active && mover.RelativeEntity != _yawBase
            || !TryGetNetEntity(mover.RelativeEntity, out var netBase)
            || Math.Abs(Angle.ShortestDistance(mover.RelativeRotation, yaw).Theta) < 0.0005)
            return;

        RaisePredictiveEvent(new RequestFirstPersonLookEvent(yaw, netBase.Value));
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        var shouldBeActive = _enabled
            && _state.CurrentState is GameplayState
            && _eye.MainViewport is ScalingViewport
            && _player.LocalEntity is { } player
            // Looking through somebody else's eyes, such as a camera or the station AI.
            && TryComp(player, out EyeComponent? eye)
            && eye.Target == null
            && _eye.CurrentEye.Position.MapId != MapId.Nullspace;

        if (!shouldBeActive)
        {
            if (Active)
                Deactivate();
            return;
        }

        if (!Active)
        {
            Active = true;
            _yawBase = null;
            _slope = 0f;
            _cursorFree = false;
            _freedByWindow = false;
            _openWindows = CountOpenWindows();
        }

        _viewport = (ScalingViewport) _eye.MainViewport;
        UpdateYaw();
        UpdateCapture();
        _rayValid = false;
    }

    private void Deactivate()
    {
        _restoreRotation |= Active;
        Active = false;
        SetCaptured(false);
        _viewport = null;
        ClearScene();
        DisposeGraphics();
    }

    private void UpdateYaw()
    {
        var player = _player.LocalEntity!.Value;
        TryComp(player, out InputMoverComponent? mover);
        var xform = Transform(player);
        var relative = mover?.RelativeEntity ?? xform.GridUid ?? xform.MapUid;
        var rotation = Exists(relative) ? _transform.GetWorldRotation(relative.Value) : Angle.Zero;

        if (_yawBase == null)
            _yaw = mover?.RelativeRotation ?? Angle.Zero;
        else if (_yawBase != relative)
            _yaw = FirstPersonCamera.RebaseYaw(_yaw, _yawBaseRotation, rotation);

        // Movement will not follow the camera, so keep the camera where movement is.
        if (_rotationLocked && mover != null)
            _yaw = mover.RelativeRotation;

        _yawBase = relative;
        _yawBaseRotation = rotation;
    }

    private void OnLook(Vector2 delta)
    {
        if (!_captured)
            return;

        var scale = RadiansPerPixel * _sensitivity;
        if (!_rotationLocked)
            _yaw = (_yaw - delta.X * scale).Reduced();

        _slope = Math.Clamp(_slope - delta.Y * scale, -MaxSlope, MaxSlope);
        _rayValid = false;
    }

    private void UpdateCapture()
    {
        var windows = CountOpenWindows();
        if (windows > _openWindows && !_cursorFree)
        {
            _cursorFree = true;
            _freedByWindow = true;
        }
        else if (windows == 0 && _freedByWindow)
        {
            _cursorFree = false;
            _freedByWindow = false;
        }

        _openWindows = windows;

        SetCaptured(!_cursorFree
            && !_focusLost
            && _ui.KeyboardFocused == null
            && !HasVisibleChild(_ui.ModalRoot));
    }

    private int CountOpenWindows()
    {
        var count = 0;
        foreach (var child in _ui.WindowRoot.Children)
        {
            if (child.Visible)
                count++;
        }

        return count;
    }

    private static bool HasVisibleChild(Control control)
    {
        foreach (var child in control.Children)
        {
            if (child.Visible)
                return true;
        }

        return false;
    }

    private void SetCaptured(bool captured)
    {
        if (_capture == null)
        {
            if (!captured)
                return;

            _capture = new FirstPersonCaptureControl(_input);
            _capture.OnLook += OnLook;
            _capture.OnUse += () => _examine.CloseTooltip();

            // Below the capture control, so that nothing in it reacts to the hidden cursor.
            _tooltips = new PopupContainer { MouseFilter = Control.MouseFilterMode.Ignore };
            _ui.PopupRoot.AddChild(_tooltips);
            LayoutContainer.SetAnchorPreset(_tooltips, LayoutContainer.LayoutPreset.Wide);

            _ui.PopupRoot.AddChild(_capture);
            LayoutContainer.SetAnchorPreset(_capture, LayoutContainer.LayoutPreset.Wide);
        }

        _capture.Target = _viewport;
        if (_captured == captured)
            return;

        _captured = captured;
        _capture.Visible = captured;
        if (captured)
            _capture.SetPositionLast();

        _clyde.MainWindow.SetRelativeMouseMode(captured);
        _ui.UpdateHovered();
    }

    private FirstPersonCamera GetCamera(Vector2 size)
        => new(_eye.CurrentEye.Position.Position, _yawBaseRotation + _yaw, _slope, size, _fov);

    /// <summary>
    /// Where things that appear at the cursor belong. While the mouse is captured, that is the crosshair.
    /// </summary>
    public ScreenCoordinates GetCursor()
    {
        return _captured && _viewport != null
            ? new ScreenCoordinates(_viewport.GlobalPixelPosition + _viewport.PixelSize / 2f, _clyde.MainWindow.Id)
            : _input.MouseScreenPosition;
    }

    private bool IsBlind()
        => TryComp(_player.LocalEntity, out BlindableComponent? blindable) && blindable.IsBlind;

    /// <summary>
    /// Projects a map position to the viewport, for things drawn next to an entity like speech bubbles.
    /// </summary>
    public Vector2 WorldToViewport(Vector2 position, Vector2 size)
    {
        // Our own popups and speech have no sensible projection. Show them below the crosshair.
        if ((position - _eye.CurrentEye.Position.Position).LengthSquared() < 0.25f)
            return new Vector2(size.X / 2f, size.Y * 0.62f);

        return GetCamera(size).TryProject(position, 0.9f, out var screen)
            ? screen
            : new Vector2(-10000f, -10000f);
    }
}
