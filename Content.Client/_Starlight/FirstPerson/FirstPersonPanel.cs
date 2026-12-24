using System.Numerics;
using Robust.Client.GameObjects;

namespace Content.Client._Starlight.FirstPerson;

public enum FirstPersonPanelKind : byte
{
    /// <summary>Solid surface, any point on it counts as a hit.</summary>
    Surface,

    /// <summary>Flat horizontal top of a low box, such as a table.</summary>
    Top,

    /// <summary>Flat sprite, hit per pixel.</summary>
    Sprite,
}

/// <summary>
/// One textured surface of the first-person scene.
/// </summary>
public struct FirstPersonPanel
{
    public FirstPersonPanelKind Kind;

    /// <summary>Index into the sprite list of the current scene.</summary>
    public int Sprite;

    /// <summary>Left and right end as seen by the viewer, in world space. Unused by tops.</summary>
    public Vector2 A, B;

    /// <summary>The same in camera space.</summary>
    public Vector2 CamA, CamB;

    /// <summary>World direction the visible side faces.</summary>
    public Vector2 Normal;

    /// <summary>Only use the middle of the sprite, for sides of things whose sprite shows them from above.</summary>
    public bool Plain;

    /// <summary>Bottom and top height.</summary>
    public float Z0, Z1;

    /// <summary>Center and rotation of the box a top belongs to.</summary>
    public Vector2 Center;
    public Angle Rotation;

    /// <summary>Hides everything behind it.</summary>
    public bool Opaque;

    public float Shade;
}

/// <summary>
/// A sprite used by one or more panels.
/// </summary>
public struct FirstPersonSprite
{
    public EntityUid Uid;
    public SpriteComponent Comp;

    /// <summary>On-screen angle the sprite is drawn at.</summary>
    public Angle Angle;

    /// <summary>Half the width of the square area captured around the sprite's center, in tiles.</summary>
    public float Extent;

    /// <summary>Use the shared glass texture instead of the entity's own sprite.</summary>
    public bool Glass;

    /// <summary>Whether any column of it ended up visible this frame.</summary>
    public bool Seen;

    /// <summary>Texture coordinates in the atlas: left, top, right, bottom.</summary>
    public Vector4 Uv;
}
