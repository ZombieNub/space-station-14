using System.Linq;
using System.Numerics;
using System.Runtime.InteropServices;
using Content.Shared.IdentityManagement;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Maps;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Client._Starlight.FirstPerson;

// Draws the scene.
public sealed partial class FirstPersonSystem
{
    private static readonly ProtoId<ShaderPrototype> FloorShaderId = "FirstPersonFloor";
    private static readonly ProtoId<ShaderPrototype> StripShaderId = "FirstPersonStrip";

    // Size in tiles of the area that floor and light are captured for.
    private const int CaptureTiles = 26;
    private const int MaskPixelsPerTile = 16;
    private const int AtlasSize = 2048;
    private const int AtlasScale = 2;

    // The engine refuses single draws above 65535 vertices, and flushes its buffer for big ones.
    private const int MaxQuadsPerDraw = 4000;
    private const int TopSlices = 4;

    [Dependency] private ILightManager _light = default!;
    [Dependency] private IOverlayManager _overlay = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IResourceCache _resource = default!;
    [Dependency] private ITileDefinitionManager _tileDef = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedRoofSystem _roof = default!;

    private Graphics? _graphics;

    private float[] _columnDepth = [];
    private Strip[] _strips = new Strip[8192];
    private float[] _stripKeys = new float[8192];
    private int _stripCount;
    private readonly DrawVertexUV2DColor[] _vertices = new DrawVertexUV2DColor[MaxQuadsPerDraw * 4];
    private ushort[]? _indices;
    private List<Entity<MapGridComponent>> _grids = new();

    /// <summary>
    /// The part of a panel visible in one column.
    /// </summary>
    private struct Strip
    {
        public int Panel;
        public int Column;
        public float Depth;

        /// <summary>Only for tops, which cover a range of depths.</summary>
        public float FarDepth;

        public float Along;
    }

    private sealed class Graphics
    {
        public required IClydeViewport Viewport;
        public required IRenderTexture Floor;
        public required IRenderTexture Mask;
        public required IRenderTexture Atlas;
        public required FirstPersonFloorOverlay Overlay;
        public required ShaderInstance FloorShader;
        public required ShaderInstance StripShader;
        public required Texture Glass;
        public required Font Font;
        public readonly Robust.Shared.Graphics.Eye Eye = new() { DrawFov = false };
    }

    private Graphics EnsureGraphics()
    {
        if (_graphics != null)
            return _graphics;

        var size = new Vector2i(CaptureTiles, CaptureTiles) * EyeManager.PixelsPerMeter;
        var color = new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb);
        var viewport = _clyde.CreateViewport(size, name: "first-person-capture");
        var floor = _clyde.CreateRenderTarget(size, color, name: "first-person-floor");
        var overlay = new FirstPersonFloorOverlay { Viewport = viewport, Target = floor };
        _overlay.AddOverlay(overlay);

        _graphics = new Graphics
        {
            Viewport = viewport,
            Floor = floor,
            Mask = _clyde.CreateRenderTarget(new Vector2i(CaptureTiles, CaptureTiles) * MaskPixelsPerTile,
                new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8),
                name: "first-person-mask"),
            Atlas = _clyde.CreateRenderTarget(new Vector2i(AtlasSize, AtlasSize), color, name: "first-person-atlas"),
            Overlay = overlay,
            FloorShader = _proto.Index(FloorShaderId).InstanceUnique(),
            StripShader = _proto.Index(StripShaderId).InstanceUnique(),
            Glass = _sprite.Frame0(new SpriteSpecifier.Rsi(new ResPath("/Textures/Structures/Windows/window.rsi"), "full")),
            Font = new VectorFont(_resource.GetResource<FontResource>("/Fonts/NotoSans/NotoSans-Regular.ttf"), 12),
        };
        return _graphics;
    }

    private void DisposeGraphics()
    {
        if (_graphics is not { } graphics)
            return;

        _graphics = null;
        _overlay.RemoveOverlay(graphics.Overlay);
        graphics.Viewport.Dispose();
        graphics.Floor.Dispose();
        graphics.Mask.Dispose();
        graphics.Atlas.Dispose();
        graphics.FloorShader.Dispose();
        graphics.StripShader.Dispose();
    }

    /// <summary>
    /// Draws the whole view into a control of the given size in pixels.
    /// </summary>
    public void Draw(DrawingHandleScreen handle, Vector2i size)
    {
        var screen = UIBox2.FromDimensions(Vector2.Zero, size);
        if (size.X <= 0 || size.Y <= 0)
            return;

        var position = _eye.CurrentEye.Position;
        if (IsBlind() || position.MapId == MapId.Nullspace)
        {
            ClearScene();
            _rayValid = false;
            handle.DrawRect(screen, Color.Black);
            return;
        }

        var graphics = EnsureGraphics();
        var camera = GetCamera(size);

        BuildScene(camera, position.MapId);
        _rayValid = false;
        RasterizeColumns(camera);

        RenderFloor(graphics, position);
        RenderMask(graphics, handle, position);
        RenderAtlas(graphics, handle);

        var lighting = IsLit(graphics.Eye, position.MapId) ? 1f : 0f;
        DrawFloor(graphics, handle, camera, screen, position.MapId, lighting);
        DrawStrips(graphics, handle, camera, lighting);
        handle.UseShader(null);

        DrawHud(graphics, handle, size);
    }

    #region Preparation

    private bool IsLit(IEye eye, MapId mapId)
        => _light.Enabled
            && _light.DrawLighting
            && eye.DrawLight
            && TryComp(_map.GetMapOrInvalid(mapId), out MapComponent? map)
            && map.LightingEnabled;

    private void RenderFloor(Graphics graphics, MapCoordinates position)
    {
        graphics.Eye.Position = position;
        graphics.Eye.DrawLight = _eye.CurrentEye.DrawLight;
        graphics.Eye.Zoom = Vector2.One;
        graphics.Viewport.Eye = graphics.Eye;
        graphics.Viewport.Render();
    }

    /// <summary>
    /// Marks where there is a floor and a ceiling, as opposed to open space.
    /// </summary>
    private void RenderMask(Graphics graphics, DrawingHandleScreen handle, MapCoordinates position)
    {
        var area = Box2.CenteredAround(position.Position, new Vector2(CaptureTiles));
        _grids.Clear();
        _map.FindGridsIntersecting(position.MapId, area, ref _grids);

        var half = CaptureTiles / 2f * MaskPixelsPerTile;
        var toMask = Matrix3x2.CreateTranslation(-position.Position)
            * Matrix3x2.CreateScale(MaskPixelsPerTile, -MaskPixelsPerTile)
            * Matrix3x2.CreateTranslation(half, half);

        handle.RenderInRenderTarget(graphics.Mask,
            () =>
            {
                foreach (var grid in _grids)
                {
                    handle.SetTransform(_transform.GetWorldMatrix(grid.Owner) * toMask);

                    // On planets the ground itself is a grid, and only buildings have a roof.
                    var planet = HasComp<MapComponent>(grid.Owner);
                    TryComp(grid.Owner, out RoofComponent? roof);

                    foreach (var tile in _map.GetTilesIntersecting(grid.Owner, grid.Comp, area))
                    {
                        if (tile.Tile.IsEmpty)
                            continue;

                        var roofed = planet
                            ? roof != null && _roof.IsRooved((grid.Owner, grid.Comp, roof), tile.GridIndices)
                            : !((ContentTileDefinition) _tileDef[tile.Tile.TypeId]).MapAtmosphere;

                        handle.DrawRect(UIBox2.FromDimensions(tile.GridIndices, Vector2.One),
                            roofed ? new Color(1f, 1f, 0f) : new Color(1f, 0f, 0f));
                    }
                }
            },
            Color.Black);
    }

    /// <summary>
    /// Draws every sprite that is visible somewhere into one big texture.
    /// </summary>
    private void RenderAtlas(Graphics graphics, DrawingHandleScreen handle)
    {
        handle.RenderInRenderTarget(graphics.Atlas,
            () =>
            {
                handle.SetTransform(Matrix3x2.Identity);
                var x = 0;
                var y = 0;
                var rowHeight = 0;

                foreach (ref var sprite in CollectionsMarshal.AsSpan(_sprites))
                {
                    if (!sprite.Seen)
                        continue;

                    var pixels = (int) MathF.Ceiling(sprite.Extent * 2f * EyeManager.PixelsPerMeter * AtlasScale);
                    // Leave a gap so that neighbors do not bleed into each other.
                    if (x + pixels + 2 > AtlasSize)
                    {
                        x = 0;
                        y += rowHeight;
                        rowHeight = 0;
                    }

                    if (y + pixels + 2 > AtlasSize)
                    {
                        // Full. Leaving the coordinates empty makes the sprite get skipped.
                        sprite.Seen = false;
                        continue;
                    }

                    var box = UIBox2.FromDimensions(new Vector2(x + 1, y + 1), new Vector2(pixels));
                    x += pixels + 2;
                    rowHeight = Math.Max(rowHeight, pixels + 2);

                    sprite.Uv = new Vector4(
                        box.Left / AtlasSize,
                        1f - box.Top / AtlasSize,
                        box.Right / AtlasSize,
                        1f - box.Bottom / AtlasSize);

                    if (sprite.Glass)
                    {
                        handle.DrawTextureRect(graphics.Glass, box);
                        continue;
                    }

                    handle.DrawEntity(sprite.Uid,
                        box.Center,
                        new Vector2(AtlasScale),
                        sprite.Angle,
                        Angle.Zero,
                        sprite.Comp.EnableDirectionOverride ? sprite.Comp.DirectionOverride : null,
                        sprite.Comp);
                }
            },
            Color.Transparent);
    }

    #endregion

    #region Rasterization

    private void RasterizeColumns(in FirstPersonCamera camera)
    {
        var columns = (int) MathF.Ceiling(camera.Size.X / _columnWidth);
        if (_columnDepth.Length < columns)
            _columnDepth = new float[columns];

        _stripCount = 0;
        Array.Fill(_columnDepth, ViewDistance, 0, columns);

        // Opaque panels first, to know how far one can see in every column.
        foreach (ref var panel in CollectionsMarshal.AsSpan(_panels))
        {
            if (!panel.Opaque || !camera.TryGetColumns(panel.CamA, panel.CamB, _columnWidth, columns, out var first, out var last))
                continue;

            for (var column = first; column <= last; column++)
            {
                if (FirstPersonCamera.TryIntersect(panel.CamA, panel.CamB, ColumnLateral(camera, column), out _, out var depth))
                    _columnDepth[column] = MathF.Min(_columnDepth[column], depth);
            }
        }

        var panels = CollectionsMarshal.AsSpan(_panels);
        for (var i = 0; i < panels.Length; i++)
        {
            ref var panel = ref panels[i];
            var isTop = panel.Kind == FirstPersonPanelKind.Top;
            int first, last;
            if (isTop)
            {
                // The footprint may surround the camera, so its columns cannot be derived from two points.
                if (camera.ToCamera(panel.Center).Y < -0.71f)
                    continue;

                (first, last) = GetTopColumns(camera, panel, columns);
            }
            else if (!camera.TryGetColumns(panel.CamA, panel.CamB, _columnWidth, columns, out first, out last))
            {
                continue;
            }

            for (var column = first; column <= last; column++)
            {
                var lateral = ColumnLateral(camera, column);
                if (isTop)
                {
                    if (!TryIntersectBox(camera, panel, lateral, out var near, out var far, out _, out _)
                        || near > _columnDepth[column])
                        continue;

                    CollectionsMarshal.AsSpan(_sprites)[panel.Sprite].Seen = true;
                    // Slices are evenly spaced on screen, which keeps the texture from swimming.
                    for (var slice = 0; slice < TopSlices; slice++)
                    {
                        AddStrip(new Strip
                        {
                            Panel = i,
                            Column = column,
                            Depth = 1f / float.Lerp(1f / near, 1f / far, slice / (float) TopSlices),
                            FarDepth = 1f / float.Lerp(1f / near, 1f / far, (slice + 1) / (float) TopSlices),
                        });
                    }

                    continue;
                }

                if (!FirstPersonCamera.TryIntersect(panel.CamA, panel.CamB, lateral, out var along, out var depth)
                    || depth > _columnDepth[column] + 0.001f)
                    continue;

                CollectionsMarshal.AsSpan(_sprites)[panel.Sprite].Seen = true;
                AddStrip(new Strip { Panel = i, Column = column, Depth = depth, FarDepth = depth, Along = along });
            }
        }

        Array.Sort(_stripKeys, _strips, 0, _stripCount);
    }

    private float ColumnLateral(in FirstPersonCamera camera, int column)
        => camera.ColumnToLateral((column + 0.5f) * _columnWidth);

    private (int First, int Last) GetTopColumns(in FirstPersonCamera camera, in FirstPersonPanel panel, int columns)
    {
        var min = float.MaxValue;
        var max = float.MinValue;
        foreach (var corner in UnitBox)
        {
            var cam = camera.ToCamera(panel.Center + panel.Rotation.RotateVec(corner));
            if (cam.Y < FirstPersonCamera.Near)
                return (0, columns - 1);

            var x = camera.LateralToColumn(cam.X / cam.Y);
            min = MathF.Min(min, x);
            max = MathF.Max(max, x);
        }

        return ((int) Math.Clamp(min / _columnWidth, 0f, columns), (int) Math.Clamp(max / _columnWidth, -1f, columns - 1));
    }

    private void AddStrip(in Strip strip)
    {
        if (_stripCount == _strips.Length)
        {
            Array.Resize(ref _strips, _stripCount * 2);
            Array.Resize(ref _stripKeys, _stripCount * 2);
        }

        // Far to near. Things on the same surface, like a grille and its window, are kept in draw depth order.
        var drawDepth = CollectionsMarshal.AsSpan(_sprites)[CollectionsMarshal.AsSpan(_panels)[strip.Panel].Sprite].Comp.DrawDepth;
        _stripKeys[_stripCount] = -strip.FarDepth + drawDepth * 1e-5f;
        _strips[_stripCount++] = strip;
    }

    #endregion

    #region Output

    private void DrawFloor(Graphics graphics, DrawingHandleScreen handle, in FirstPersonCamera camera, UIBox2 screen, MapId mapId, float lighting)
    {
        var shader = graphics.FloorShader;
        shader.SetParameter("LIGHT_TEXTURE", graphics.Viewport.LightRenderTarget.Texture);
        shader.SetParameter("MASK_TEXTURE", graphics.Mask.Texture);
        shader.SetParameter("size", camera.Size);
        shader.SetParameter("focal", camera.Focal);
        shader.SetParameter("slope", camera.Slope);
        shader.SetParameter("eyeHeight", FirstPersonCamera.EyeHeight);
        shader.SetParameter("forward", camera.Forward);
        shader.SetParameter("right", camera.Right);
        shader.SetParameter("range", (float) CaptureTiles);
        shader.SetParameter("viewDistance", ViewDistance);
        shader.SetParameter("lighting", lighting);

        var toGrid = Exists(_yawBase) ? _transform.GetInvWorldMatrix(_yawBase.Value) : Matrix3x2.Identity;
        shader.SetParameter("gridPosition", Vector2.Transform(camera.Position, toGrid));
        shader.SetParameter("gridForward", Vector2.TransformNormal(camera.Forward, toGrid));
        shader.SetParameter("gridRight", Vector2.TransformNormal(camera.Right, toGrid));

        // Only planets have a sky, everything else is in space.
        var sky = Vector3.Zero;
        var mapUid = _map.GetMapOrInvalid(mapId);
        if (HasComp<MapGridComponent>(mapUid) && TryComp(mapUid, out MapLightComponent? mapLight))
            sky = new Vector3(mapLight.AmbientLightColor.R, mapLight.AmbientLightColor.G, mapLight.AmbientLightColor.B);
        shader.SetParameter("sky", sky);

        handle.UseShader(shader);
        handle.DrawTextureRect(graphics.Floor.Texture, screen);
    }

    private void DrawStrips(Graphics graphics, DrawingHandleScreen handle, in FirstPersonCamera camera, float lighting)
    {
        graphics.StripShader.SetParameter("LIGHT_TEXTURE", graphics.Viewport.LightRenderTarget.Texture);
        graphics.StripShader.SetParameter("lighting", lighting);
        handle.UseShader(graphics.StripShader);

        EnsureRay();
        var target = _rayHits.Count > 0 ? _rayHits[0].Uid : EntityUid.Invalid;
        var panels = CollectionsMarshal.AsSpan(_panels);
        var sprites = CollectionsMarshal.AsSpan(_sprites);
        var quads = 0;

        for (var i = 0; i < _stripCount; i++)
        {
            ref var strip = ref _strips[i];
            ref var panel = ref panels[strip.Panel];
            ref var sprite = ref sprites[panel.Sprite];
            if (!sprite.Seen)
                continue;

            var left = (float) strip.Column * _columnWidth;
            var right = left + _columnWidth;
            var lateral = ColumnLateral(camera, strip.Column);
            var top = camera.HeightToRow(panel.Z1, strip.FarDepth);
            var bottom = camera.HeightToRow(panel.Z0, strip.Depth);
            if (bottom < 0f || top > camera.Size.Y || bottom <= top)
                continue;

            Vector2 uvTop, uvBottom, lightTop, lightBottom;
            if (panel.Kind == FirstPersonPanelKind.Top)
            {
                TryIntersectBox(camera, panel, lateral, out _, out _, out var origin, out var direction);
                uvTop = AtlasUv(sprite.Uv, origin + direction * strip.FarDepth);
                uvBottom = AtlasUv(sprite.Uv, origin + direction * strip.Depth);
                lightTop = LightUv(camera, camera.RayPoint(lateral, strip.FarDepth));
                lightBottom = LightUv(camera, camera.RayPoint(lateral, strip.Depth));
            }
            else
            {
                var part = panel.Plain ? 0.4f : 1f;
                uvTop = AtlasUv(sprite.Uv, new Vector2(strip.Along - 0.5f, 0.5f) * part);
                uvBottom = AtlasUv(sprite.Uv, new Vector2(strip.Along - 0.5f, -0.5f) * part);
                // Light does not reach into walls, so look it up a bit in front of them.
                var lit = camera.RayPoint(lateral, strip.Depth);
                if (panel.Kind == FirstPersonPanelKind.Surface)
                    lit += panel.Normal * 0.3f;
                lightTop = lightBottom = LightUv(camera, lit);
            }

            var shade = Math.Clamp(1.15f - strip.Depth / ViewDistance, 0f, 1f) * panel.Shade;
            var color = new Color(shade, panel.Opaque ? 1f : 0f, sprite.Uid == target ? 1f : 0f);

            var v = quads * 4;
            _vertices[v] = new DrawVertexUV2DColor(new Vector2(left, top), uvTop, color) { UV2 = lightTop };
            _vertices[v + 1] = new DrawVertexUV2DColor(new Vector2(right, top), uvTop, color) { UV2 = lightTop };
            _vertices[v + 2] = new DrawVertexUV2DColor(new Vector2(right, bottom), uvBottom, color) { UV2 = lightBottom };
            _vertices[v + 3] = new DrawVertexUV2DColor(new Vector2(left, bottom), uvBottom, color) { UV2 = lightBottom };

            if (++quads == MaxQuadsPerDraw)
            {
                FlushQuads(graphics, handle, quads);
                quads = 0;
            }
        }

        FlushQuads(graphics, handle, quads);
    }

    /// <param name="position">Position on the sprite, from -0.5 to 0.5 with Y pointing up.</param>
    private static Vector2 AtlasUv(Vector4 uv, Vector2 position)
        => new(float.Lerp(uv.X, uv.Z, Math.Clamp(position.X + 0.5f, 0f, 1f)),
            float.Lerp(uv.W, uv.Y, Math.Clamp(position.Y + 0.5f, 0f, 1f)));

    private static Vector2 LightUv(in FirstPersonCamera camera, Vector2 world)
        => (world - camera.Position) / CaptureTiles + new Vector2(0.5f);

    private void FlushQuads(Graphics graphics, DrawingHandleScreen handle, int quads)
    {
        if (quads == 0)
            return;

        if (_indices == null)
        {
            _indices = new ushort[MaxQuadsPerDraw * 6];
            for (var i = 0; i < MaxQuadsPerDraw; i++)
            {
                _indices[i * 6] = (ushort) (i * 4);
                _indices[i * 6 + 1] = (ushort) (i * 4 + 1);
                _indices[i * 6 + 2] = (ushort) (i * 4 + 2);
                _indices[i * 6 + 3] = (ushort) (i * 4);
                _indices[i * 6 + 4] = (ushort) (i * 4 + 2);
                _indices[i * 6 + 5] = (ushort) (i * 4 + 3);
            }
        }

        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList,
            graphics.Atlas.Texture,
            _indices.AsSpan(0, quads * 6),
            _vertices.AsSpan(0, quads * 4));
    }

    private void DrawHud(Graphics graphics, DrawingHandleScreen handle, Vector2i size)
    {
        var center = (Vector2) size / 2f;
        var color = Color.White.WithAlpha(0.8f);
        handle.DrawRect(UIBox2.FromDimensions(center - new Vector2(7f, 1f), new Vector2(14f, 2f)), color);
        handle.DrawRect(UIBox2.FromDimensions(center - new Vector2(1f, 7f), new Vector2(2f, 14f)), color);

        if (_rayHits.Count == 0 || TerminatingOrDeleted(_rayHits[0].Uid))
            return;

        // Goes through the identity system so that this does not reveal who is behind a mask.
        var name = Identity.Name(_rayHits[0].Uid, EntityManager, _player.LocalEntity);
        var width = handle.GetDimensions(graphics.Font, name, 1f).X;
        handle.DrawString(graphics.Font, center + new Vector2(-width / 2f, 14f), name, color);
    }

    #endregion
}
