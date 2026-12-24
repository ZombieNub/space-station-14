using System.Numerics;
using System.Runtime.InteropServices;
using Content.Client.Clickable;
using Robust.Client.GameObjects;
using Robust.Shared.Map;

namespace Content.Client._Starlight.FirstPerson;

// Finds out what is under the crosshair.
public sealed partial class FirstPersonSystem
{
    [Dependency] private EntityQuery<ClickableComponent> _clickableQuery = default!;

    private readonly List<RayHit> _rayHits = new();
    private bool _rayValid;
    private MapCoordinates _rayPoint;
    private MapCoordinates? _rayFloor;

    private readonly record struct RayHit(EntityUid Uid, float Depth, int DrawDepth);

    /// <summary>
    /// The map position the crosshair points at.
    /// </summary>
    public MapCoordinates GetAimPoint()
    {
        EnsureRay();
        return _rayPoint;
    }

    /// <summary>
    /// Entities under the crosshair, nearest first, provided that <paramref name="coordinates"/> came from
    /// <see cref="GetAimPoint"/>.
    /// </summary>
    /// <param name="floor">Where the ray hits the floor, if nothing solid is in the way.</param>
    public bool TryGetAimedEntities(MapCoordinates coordinates, List<EntityUid> entities, out MapCoordinates? floor)
    {
        floor = null;
        if (!Active)
            return false;

        EnsureRay();
        // Not exact because the position may have been converted to grid coordinates and back.
        if (coordinates.MapId != _rayPoint.MapId || (coordinates.Position - _rayPoint.Position).LengthSquared() > 1e-5f)
            return false;

        foreach (var hit in _rayHits)
        {
            if (!TerminatingOrDeleted(hit.Uid) && !entities.Contains(hit.Uid))
                entities.Add(hit.Uid);
        }

        floor = _rayFloor;
        return true;
    }

    private void EnsureRay()
    {
        if (_rayValid)
            return;

        _rayValid = true;
        _rayHits.Clear();
        _rayFloor = null;

        // The center ray does not depend on the size of the screen.
        var camera = GetCamera(Vector2.One);
        var mapId = _eye.CurrentEye.Position.MapId;

        var end = ViewDistance;
        var hitsFloor = false;
        if (camera.Slope < 0f && FirstPersonCamera.EyeHeight / -camera.Slope < end)
        {
            end = FirstPersonCamera.EyeHeight / -camera.Slope;
            hitsFloor = true;
        }

        foreach (ref var panel in CollectionsMarshal.AsSpan(_panels))
        {
            ref var sprite = ref CollectionsMarshal.AsSpan(_sprites)[panel.Sprite];
            if (!TryHit(camera, panel, sprite, out var depth) || depth > ViewDistance)
                continue;

            if (panel.Opaque && depth < end)
            {
                end = depth;
                hitsFloor = false;
            }

            if (_clickableQuery.HasComp(sprite.Uid))
                _rayHits.Add(new RayHit(sprite.Uid, depth, sprite.Comp.DrawDepth));
        }

        _rayHits.RemoveAll(hit => hit.Depth > end + 0.001f);
        _rayHits.Sort(static (x, y) =>
        {
            // A window and the grille inside it share the same surface.
            if (MathF.Abs(x.Depth - y.Depth) > 0.001f)
                return x.Depth.CompareTo(y.Depth);
            return y.DrawDepth.CompareTo(x.DrawDepth);
        });

        if (hitsFloor)
            _rayFloor = new MapCoordinates(camera.RayPoint(0f, end), mapId);

        // Go slightly past the surface, so that aiming at a wall selects the wall's tile and not the one in front of it.
        var aimed = _rayHits.Count > 0 ? _rayHits[0].Depth + 0.02f : hitsFloor ? end : end + 0.02f;
        _rayPoint = new MapCoordinates(camera.RayPoint(0f, aimed), mapId);
    }

    private bool TryHit(in FirstPersonCamera camera, in FirstPersonPanel panel, in FirstPersonSprite sprite, out float depth)
    {
        if (panel.Kind == FirstPersonPanelKind.Top)
        {
            depth = (panel.Z0 - FirstPersonCamera.EyeHeight) / Math.Min(camera.Slope, -1e-6f);
            return camera.Slope < 0f
                && TryIntersectBox(camera, panel, 0f, out var near, out var far, out _, out _)
                && depth >= near
                && depth <= far;
        }

        if (!FirstPersonCamera.TryIntersect(camera.ToCamera(panel.A), camera.ToCamera(panel.B), 0f, out var along, out depth))
            return false;

        var height = camera.CenterHeight(depth);
        if (height < panel.Z0 || height > panel.Z1)
            return false;

        if (panel.Kind == FirstPersonPanelKind.Surface)
            return true;

        if (TerminatingOrDeleted(sprite.Uid) || !_clickableQuery.TryComp(sprite.Uid, out var clickable))
            return false;

        var up = (height - panel.Z0) / (panel.Z1 - panel.Z0);
        var position = new Vector2(along - 0.5f, up - 0.5f) * (sprite.Extent * 2f);
        return _clickable.CheckUprightClick((sprite.Uid, clickable, sprite.Comp), position, sprite.Angle);
    }

    /// <summary>
    /// Finds where a column's ray enters and leaves the tile-sized footprint of a <see cref="FirstPersonPanelKind.Top"/>.
    /// </summary>
    private static bool TryIntersectBox(
        in FirstPersonCamera camera,
        in FirstPersonPanel panel,
        float lateral,
        out float near,
        out float far,
        out Vector2 origin,
        out Vector2 direction)
    {
        origin = (-panel.Rotation).RotateVec(camera.Position - panel.Center);
        direction = (-panel.Rotation).RotateVec(camera.Forward + camera.Right * lateral);
        near = FirstPersonCamera.Near;
        far = float.MaxValue;

        return Slab(origin.X, direction.X, ref near, ref far) && Slab(origin.Y, direction.Y, ref near, ref far);

        static bool Slab(float start, float step, ref float near, ref float far)
        {
            if (MathF.Abs(step) < 1e-6f)
                return MathF.Abs(start) <= 0.5f;

            var a = (-0.5f - start) / step;
            var b = (0.5f - start) / step;
            near = MathF.Max(near, MathF.Min(a, b));
            far = MathF.Min(far, MathF.Max(a, b));
            return near < far;
        }
    }
}
