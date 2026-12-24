using System.Numerics;

namespace Content.Client._Starlight.FirstPerson;

/// <summary>
/// Pinhole camera for the first-person renderer. World X/Y are the usual map axes, Z is height above the floor in tiles.
/// </summary>
/// <remarks>
/// There is no real pitch. <see cref="Slope"/> shifts the picture vertically, which keeps walls vertical on screen
/// so that every wall can be drawn as columns of constant depth.
/// </remarks>
public readonly struct FirstPersonCamera
{
    public const float EyeHeight = 0.55f;
    public const float WallHeight = 1f;
    public const float Near = 0.05f;

    public readonly Vector2 Position;
    public readonly Vector2 Forward;
    public readonly Vector2 Right;

    /// <summary>Height gained per tile of depth along the center ray.</summary>
    public readonly float Slope;

    /// <summary>Screen size in pixels.</summary>
    public readonly Vector2 Size;

    /// <summary>Focal length in pixels.</summary>
    public readonly float Focal;

    public FirstPersonCamera(Vector2 position, Angle yaw, float slope, Vector2 size, float fovDegrees)
    {
        Position = position;
        Forward = yaw.RotateVec(Vector2.UnitY);
        Right = new Vector2(Forward.Y, -Forward.X);
        Slope = slope;
        Size = size;
        Focal = size.X / 2f / MathF.Tan(float.DegreesToRadians(Math.Clamp(fovDegrees, 30f, 140f)) / 2f);
    }

    /// <summary>
    /// Converts a world position to camera space: X is to the right, Y is depth.
    /// </summary>
    public Vector2 ToCamera(Vector2 world)
    {
        var rel = world - Position;
        return new Vector2(Vector2.Dot(rel, Right), Vector2.Dot(rel, Forward));
    }

    /// <summary>
    /// Sideways distance per tile of depth for the ray through a screen column.
    /// </summary>
    public float ColumnToLateral(float x)
        => (x - Size.X / 2f) / Focal;

    public float LateralToColumn(float lateral)
        => Size.X / 2f + Focal * lateral;

    public float HeightToRow(float z, float depth)
        => Size.Y / 2f - Focal * ((z - EyeHeight) / depth - Slope);

    /// <summary>
    /// Height of the center ray at a depth.
    /// </summary>
    public float CenterHeight(float depth)
        => EyeHeight + Slope * depth;

    public Vector2 RayPoint(float lateral, float depth)
        => Position + (Forward + Right * lateral) * depth;

    /// <summary>
    /// Projects a world position to the screen. Fails when it is behind the camera.
    /// </summary>
    public bool TryProject(Vector2 world, float z, out Vector2 screen)
    {
        var cam = ToCamera(world);
        if (cam.Y < Near)
        {
            screen = default;
            return false;
        }

        screen = new Vector2(LateralToColumn(cam.X / cam.Y), HeightToRow(z, cam.Y));
        return true;
    }

    /// <summary>
    /// Intersects the vertical plane through a column with a wall segment given in camera space.
    /// </summary>
    /// <param name="along">Fraction from <paramref name="a"/> to <paramref name="b"/>.</param>
    public static bool TryIntersect(Vector2 a, Vector2 b, float lateral, out float along, out float depth)
    {
        var dir = b - a;
        var denominator = dir.X - lateral * dir.Y;
        if (MathF.Abs(denominator) < 1e-6f)
        {
            along = depth = 0f;
            return false;
        }

        along = (lateral * a.Y - a.X) / denominator;
        depth = a.Y + along * dir.Y;
        return along is >= 0f and <= 1f && depth >= Near;
    }

    /// <summary>
    /// Range of columns a camera space segment can cover, after clipping it to the near plane.
    /// </summary>
    public bool TryGetColumns(Vector2 a, Vector2 b, int columnWidth, int columnCount, out int first, out int last)
    {
        first = last = 0;
        if (a.Y < Near && b.Y < Near)
            return false;

        if (a.Y < Near)
            a = Vector2.Lerp(b, a, (b.Y - Near) / (b.Y - a.Y));
        else if (b.Y < Near)
            b = Vector2.Lerp(a, b, (a.Y - Near) / (a.Y - b.Y));

        var xa = LateralToColumn(a.X / a.Y);
        var xb = LateralToColumn(b.X / b.Y);
        var min = MathF.Min(xa, xb);
        var max = MathF.Max(xa, xb);
        if (max < 0f || min > Size.X)
            return false;

        first = (int) MathF.Max(0f, MathF.Floor(min / columnWidth));
        last = (int) MathF.Min(columnCount - 1, MathF.Floor(max / columnWidth));
        return first <= last;
    }

    /// <summary>
    /// Keeps the camera pointing the same way in the world when the grid its yaw is measured against changes.
    /// </summary>
    public static Angle RebaseYaw(Angle relativeYaw, Angle oldBase, Angle newBase)
        => (relativeYaw + oldBase - newBase).Reduced();
}
