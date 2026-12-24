using System.Numerics;
using Content.Client.IconSmoothing;
using Content.Shared.Climbing.Components;
using Content.Shared.Doors.Components;
using Content.Shared.Item;
using Content.Shared.Wall;
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using DrawDepth = Content.Shared.DrawDepth.DrawDepth;

namespace Content.Client._Starlight.FirstPerson;

// Turns the 2D world into upright panels.
public sealed partial class FirstPersonSystem
{
    /// <summary>
    /// How far one can see, in tiles. The server only sends entities within about this distance.
    /// </summary>
    private const float ViewDistance = 12.5f;

    private const float TableHeight = 0.4f;

    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private SpriteTreeSystem _spriteTree = default!;
    [Dependency] private EntityQuery<ClimbableComponent> _climbableQuery = default!;
    [Dependency] private EntityQuery<DoorComponent> _doorQuery = default!;
    [Dependency] private EntityQuery<FixturesComponent> _fixturesQuery = default!;
    [Dependency] private EntityQuery<IconSmoothComponent> _smoothQuery = default!;
    [Dependency] private EntityQuery<ItemComponent> _itemQuery = default!;
    [Dependency] private EntityQuery<OccluderComponent> _occluderQuery = default!;
    [Dependency] private EntityQuery<PhysicsComponent> _physicsQuery = default!;
    [Dependency] private EntityQuery<WallMountComponent> _mountQuery = default!;

    private readonly HashSet<Entity<SpriteComponent, TransformComponent>> _nearby = new();
    private readonly List<SceneEntity> _entities = new();
    private readonly HashSet<(EntityUid Grid, Vector2i Tile)> _wallTiles = new();
    private readonly HashSet<(EntityUid Grid, Vector2i Tile)> _tableTiles = new();
    private readonly List<FirstPersonPanel> _panels = new();
    private readonly List<FirstPersonSprite> _sprites = new();

    private enum Shape : byte
    {
        Billboard,
        Wall,
        Window,
        Table,
        Door,
        Thin,
        Mount,
    }

    private readonly record struct SceneEntity(
        Entity<SpriteComponent, TransformComponent> Entity,
        Shape Shape,
        Box2 Bounds);

    private void ClearScene()
    {
        _nearby.Clear();
        _entities.Clear();
        _wallTiles.Clear();
        _tableTiles.Clear();
        _panels.Clear();
        _sprites.Clear();
    }

    private void BuildScene(in FirstPersonCamera camera, MapId mapId)
    {
        ClearScene();

        var area = Box2.CenteredAround(camera.Position, new Vector2(ViewDistance * 2f));
        _spriteTree.QueryAabb(_nearby, mapId, area);

        var player = _player.LocalEntity;
        var container = player != null ? Transform(player.Value).ParentUid : EntityUid.Invalid;

        foreach (var entity in _nearby)
        {
            var (uid, sprite, xform) = entity;
            // The floor capture already contains everything below this depth. The container check is for lockers.
            if (uid == player || uid == container || !sprite.Visible || sprite.DrawDepth < FirstPersonFloorOverlay.FloorDepth)
                continue;

            var shape = Classify(entity, out var bounds);
            _entities.Add(new SceneEntity(entity, shape, bounds));

            if (shape is Shape.Wall or Shape.Window)
                _wallTiles.Add((xform.ParentUid, TileOf(xform)));
            else if (shape == Shape.Table)
                _tableTiles.Add((xform.ParentUid, TileOf(xform)));
        }

        foreach (var entity in _entities)
        {
            AddEntity(camera, entity);
        }
    }

    private static Vector2i TileOf(TransformComponent xform)
        => xform.LocalPosition.Floored();

    private Shape Classify(Entity<SpriteComponent, TransformComponent> entity, out Box2 bounds)
    {
        var (uid, sprite, xform) = entity;
        bounds = Box2.UnitCentered;

        if (!xform.Anchored)
            return Shape.Billboard;

        var hasBounds = TryGetHardBounds(uid, out var hard);
        var width = hard.Width;
        var height = hard.Height;
        var thin = hasBounds && Math.Min(width, height) < 0.4f && Math.Max(width, height) >= 0.9f;

        if (thin)
        {
            bounds = hard;
            return Shape.Thin;
        }

        if (_doorQuery.HasComp(uid))
            return Shape.Door;

        if (_occluderQuery.TryComp(uid, out var occluder) && occluder.Enabled)
            return Shape.Wall;

        if (hasBounds && _smoothQuery.HasComp(uid))
        {
            if (_climbableQuery.HasComp(uid))
                return Shape.Table;

            if (width >= 0.95f && height >= 0.95f
                && sprite.DrawDepth is (int) DrawDepth.Walls or (int) DrawDepth.WallTops)
                return Shape.Window;
        }

        if (_mountQuery.HasComp(uid) || sprite.DrawDepth == (int) DrawDepth.WallMountedItems)
            return Shape.Mount;

        return Shape.Billboard;
    }

    private bool TryGetHardBounds(EntityUid uid, out Box2 bounds)
    {
        bounds = default;
        if (!_fixturesQuery.TryComp(uid, out var fixtures))
            return false;

        var found = false;
        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (!fixture.Hard)
                continue;

            for (var i = 0; i < fixture.Shape.ChildCount; i++)
            {
                var box = fixture.Shape.ComputeAABB(Robust.Shared.Physics.Transform.Empty, i);
                bounds = found ? bounds.Union(box) : box;
                found = true;
            }
        }

        return found;
    }

    private void AddEntity(in FirstPersonCamera camera, in SceneEntity entity)
    {
        var (uid, sprite, xform) = entity.Entity;
        var (position, rotation) = _transform.GetWorldPositionRotation(xform);

        var cam = camera.ToCamera(position);
        if (cam.Y < -2f || cam.LengthSquared() > (ViewDistance + 1f) * (ViewDistance + 1f))
            return;

        switch (entity.Shape)
        {
            case Shape.Wall:
                AddBox(camera, uid, sprite, position, rotation, _occluderQuery.Comp(uid).Polygon, 1f, true);
                break;

            case Shape.Window:
                AddBox(camera, uid, sprite, position, rotation, UnitBox, 1f, false);
                break;

            case Shape.Table:
                AddTable(camera, uid, sprite, xform, position, rotation);
                break;

            case Shape.Door:
                AddDoor(camera, uid, sprite, xform, position);
                break;

            case Shape.Thin:
                AddThin(camera, uid, sprite, position, rotation, entity.Bounds);
                break;

            case Shape.Mount:
                AddMount(camera, uid, sprite, xform, position, rotation);
                break;

            default:
                AddBillboard(camera, uid, sprite, xform, position, rotation);
                break;
        }
    }

    private static readonly Vector2[] UnitBox =
    [
        new(-0.5f, 0.5f),
        new(0.5f, 0.5f),
        new(0.5f, -0.5f),
        new(-0.5f, -0.5f),
    ];

    private int AddSprite(EntityUid uid, SpriteComponent comp, Angle angle, float extent = 0.5f, bool glass = false)
    {
        _sprites.Add(new FirstPersonSprite
        {
            Uid = uid,
            Comp = comp,
            Angle = angle,
            Extent = extent,
            Glass = glass,
        });
        return _sprites.Count - 1;
    }

    private void AddPanel(
        in FirstPersonCamera camera,
        int sprite,
        FirstPersonPanelKind kind,
        Vector2 a,
        Vector2 b,
        float z0,
        float z1,
        bool opaque = false,
        float shade = 1f,
        bool plain = false)
    {
        var camA = camera.ToCamera(a);
        var camB = camera.ToCamera(b);

        // Make sure A is on the left so that sprites are never mirrored.
        if (camA.X * camB.Y - camB.X * camA.Y > 0f)
        {
            (a, b) = (b, a);
            (camA, camB) = (camB, camA);
        }

        var along = b - a;
        var normal = new Vector2(-along.Y, along.X);
        if (normal != Vector2.Zero)
            normal = Vector2.Normalize(normal);
        if (Vector2.Dot(normal, camera.Position - a) < 0f)
            normal = -normal;

        _panels.Add(new FirstPersonPanel
        {
            Kind = kind,
            Sprite = sprite,
            A = a,
            B = b,
            CamA = camA,
            CamB = camB,
            Normal = normal,
            Z0 = z0,
            Z1 = z1,
            Opaque = opaque,
            Shade = shade,
            Plain = plain,
        });
    }

    private void AddBox(
        in FirstPersonCamera camera,
        EntityUid uid,
        SpriteComponent comp,
        Vector2 position,
        Angle rotation,
        ReadOnlySpan<Vector2> polygon,
        float height,
        bool opaque,
        float shade = 1f)
    {
        var center = Vector2.Zero;
        foreach (var vertex in polygon)
        {
            center += vertex / polygon.Length;
        }

        center = position + rotation.RotateVec(center);
        var sprite = -1;

        for (var i = 0; i < polygon.Length; i++)
        {
            var a = position + rotation.RotateVec(polygon[i]);
            var b = position + rotation.RotateVec(polygon[(i + 1) % polygon.Length]);
            var normal = new Vector2(-(b - a).Y, (b - a).X);
            if (Vector2.Dot(normal, a - center) < 0f)
                normal = -normal;

            // Facing away.
            if (Vector2.Dot(normal, camera.Position - a) <= 0f)
                continue;

            if (sprite < 0)
                sprite = AddSprite(uid, comp, Angle.Zero);

            // Shade two of the sides slightly so that corners stand out, as DOOM did.
            var side = MathF.Abs(normal.X) > MathF.Abs(normal.Y) ? 0.82f : 1f;
            AddPanel(camera, sprite, FirstPersonPanelKind.Surface, a, b, 0f, height, opaque, shade * side);
        }
    }

    private void AddTable(in FirstPersonCamera camera, EntityUid uid, SpriteComponent comp, TransformComponent xform, Vector2 position, Angle rotation)
    {
        // Table sprites leave a small margin on sides that are not connected to another table.
        const float margin = 1.5f / 32f;
        var sprite = AddSprite(uid, comp, Angle.Zero);
        var grid = _transform.GetWorldRotation(xform.ParentUid);
        var tile = TileOf(xform);

        for (var i = 0; i < 4; i++)
        {
            var side = DirectionOf(i);
            var next = DirectionOf(i + 1);
            if (HasTable(side))
                continue;

            var normal = (Vector2) side * (0.5f - margin);
            var a = normal + (Vector2) next * (HasTable(next) ? 0.5f : 0.5f - margin);
            var b = normal - (Vector2) next * (HasTable(-next) ? 0.5f : 0.5f - margin);
            a = position + grid.RotateVec(a);
            b = position + grid.RotateVec(b);
            if (Vector2.Dot(grid.RotateVec(side), camera.Position - a) <= 0f)
                continue;

            AddPanel(camera, sprite, FirstPersonPanelKind.Surface, a, b, 0f, TableHeight, shade: side.X != 0 ? 0.5f : 0.6f, plain: true);
        }

        bool HasTable(Vector2i direction) => _tableTiles.Contains((xform.ParentUid, tile + direction));

        static Vector2i DirectionOf(int index) => (index % 4) switch
        {
            0 => Vector2i.Up,
            1 => Vector2i.Right,
            2 => Vector2i.Down,
            _ => Vector2i.Left,
        };

        var edge = camera.Right * 0.71f;
        _panels.Add(new FirstPersonPanel
        {
            Kind = FirstPersonPanelKind.Top,
            Sprite = sprite,
            A = position - edge,
            B = position + edge,
            CamA = camera.ToCamera(position - edge),
            CamB = camera.ToCamera(position + edge),
            Z0 = TableHeight,
            Z1 = TableHeight,
            Center = position,
            Rotation = rotation,
            Shade = 1f,
        });
    }

    private void AddDoor(in FirstPersonCamera camera, EntityUid uid, SpriteComponent comp, TransformComponent xform, Vector2 position)
    {
        var grid = xform.ParentUid;
        var tile = TileOf(xform);
        var alongX = _wallTiles.Contains((grid, tile + Vector2i.Left)) || _wallTiles.Contains((grid, tile + Vector2i.Right));
        // In a double door only one neighbor is a wall. If there are none at all, any direction will do.
        var axis = _transform.GetWorldRotation(grid).RotateVec(alongX ? Vector2.UnitX : Vector2.UnitY) / 2f;

        var opaque = _occluderQuery.TryComp(uid, out var occluder) && occluder.Enabled;
        var closed = !_physicsQuery.TryComp(uid, out var physics) || physics.CanCollide;
        AddPanel(camera,
            AddSprite(uid, comp, Angle.Zero),
            closed ? FirstPersonPanelKind.Surface : FirstPersonPanelKind.Sprite,
            position - axis,
            position + axis,
            0f,
            1f,
            opaque);
    }

    private void AddThin(in FirstPersonCamera camera, EntityUid uid, SpriteComponent comp, Vector2 position, Angle rotation, Box2 bounds)
    {
        var axis = bounds.Width > bounds.Height
            ? new Vector2(bounds.Width / 2f, 0f)
            : new Vector2(0f, bounds.Height / 2f);
        var center = position + rotation.RotateVec(bounds.Center);
        axis = rotation.RotateVec(axis);

        // Railings.
        if (_climbableQuery.HasComp(uid))
        {
            AddPanel(camera, AddSprite(uid, comp, Angle.Zero), FirstPersonPanelKind.Surface, center - axis, center + axis, 0f, 0.5f);
            return;
        }

        // Seen from above these are only a thin line, which is useless as a texture.
        var open = _doorQuery.HasComp(uid) && _physicsQuery.TryComp(uid, out var physics) && !physics.CanCollide;
        AddPanel(camera,
            AddSprite(uid, comp, Angle.Zero, glass: !open),
            open ? FirstPersonPanelKind.Sprite : FirstPersonPanelKind.Surface,
            center - axis,
            center + axis,
            0f,
            1f);
    }

    private void AddMount(in FirstPersonCamera camera, EntityUid uid, SpriteComponent comp, TransformComponent xform, Vector2 position, Angle rotation)
    {
        const float gap = 0.015f;
        var inWall = _wallTiles.Contains((xform.ParentUid, TileOf(xform)));
        _mountQuery.TryComp(uid, out var mount);
        var facing = rotation + (mount?.Direction ?? Angle.Zero);

        // Lights hang in front of the wall instead of inside it.
        if (!inWall)
        {
            AddFace(camera, facing, -0.5f + gap);
            return;
        }

        if (mount == null || mount.Arc.Theta < Math.Tau - 0.01)
        {
            AddFace(camera, facing, 0.5f + gap);
            return;
        }

        // Readable from everywhere. Sides that touch another wall end up hidden behind it.
        var grid = _transform.GetWorldRotation(xform.ParentUid);
        for (var i = 0; i < 4; i++)
        {
            AddFace(camera, grid + Angle.FromDegrees(90 * i), 0.5f + gap);
        }

        void AddFace(in FirstPersonCamera cam, Angle angle, float offset)
        {
            var direction = angle.ToWorldVec();
            var center = position + direction * offset;
            if (Vector2.Dot(cam.Position - center, direction) <= 0f)
                return;

            var axis = new Vector2(-direction.Y, direction.X) / 2f;
            AddPanel(cam, AddSprite(uid, comp, Angle.Zero), FirstPersonPanelKind.Sprite, center - axis, center + axis, 0f, 1f);
        }
    }

    private void AddBillboard(in FirstPersonCamera camera, EntityUid uid, SpriteComponent comp, TransformComponent xform, Vector2 position, Angle rotation)
    {
        var offset = position - camera.Position;
        if (Vector2.Dot(offset, camera.Forward) < 0.25f)
            return;

        var bounds = _sprite.GetLocalBounds((uid, comp)).Translated(comp.Offset);
        var extent = MathF.Max(MathF.Max(-bounds.Left, bounds.Right), MathF.Max(-bounds.Bottom, bounds.Top));
        extent = Math.Clamp(MathF.Ceiling(extent * 4f) / 4f, 0.5f, 3f);

        var scale = 1f;
        var center = MathF.Max(0.5f, -bounds.Bottom);
        if (_itemQuery.HasComp(uid))
        {
            // Item sprites float in the middle of their tile. Put them on the floor.
            scale = 0.7f;
            center = 0.22f;
        }
        else if (Math.Abs(Math.Sin(comp.Rotation.Theta)) > 0.7)
        {
            // Lying down.
            center = 0.25f;
        }

        if (_tableTiles.Contains((xform.ParentUid, TileOf(xform))))
            center += TableHeight;

        var half = extent * scale;
        var axis = camera.Right * half;
        AddPanel(camera,
            AddSprite(uid, comp, GetBillboardAngle(comp, rotation, offset), extent),
            FirstPersonPanelKind.Sprite,
            position - axis,
            position + axis,
            center - half,
            center + half);
    }

    /// <summary>
    /// The angle to draw a sprite at so that it shows the side that faces the viewer.
    /// </summary>
    private Angle GetBillboardAngle(SpriteComponent comp, Angle rotation, Vector2 fromViewer)
    {
        var angle = rotation - (new Angle(fromViewer) - Angle.FromDegrees(90));

        // Not physically turned, so the angle only selects which side is shown.
        if (comp.NoRotation)
            return angle;

        foreach (var layer in comp.AllLayers)
        {
            if (layer is SpriteComponent.Layer { ActualRsi: { } rsi } rsiLayer
                && rsi.TryGetState(rsiLayer.State, out var state)
                && state.RsiDirections != RsiDirectionType.Dir1)
                return angle.RoundToCardinalAngle();
        }

        return Angle.Zero;
    }
}
