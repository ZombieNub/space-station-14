using System.Numerics;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using DrawDepth = Content.Shared.DrawDepth.DrawDepth;

namespace Content.Client._Starlight.FirstPerson;

/// <summary>
/// Copies the half-drawn top-down picture out of the capture viewport, after everything that lies flat on the floor has
/// been drawn but before anything that stands on it.
/// </summary>
public sealed class FirstPersonFloorOverlay : Robust.Client.Graphics.Overlay
{
    /// <summary>
    /// Entities with a lower draw depth are part of the floor.
    /// </summary>
    public const int FloorDepth = (int) DrawDepth.DeadMobs;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities;
    public override bool RequestScreenTexture => true;

    public IClydeViewport? Viewport;
    public IRenderTexture? Target;

    public FirstPersonFloorOverlay()
    {
        ZIndex = FloorDepth;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
        => Target != null && args.Viewport == Viewport;

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture is not { } source || Target is not { } target)
            return;

        var handle = args.WorldHandle;
        handle.RenderInRenderTarget(target,
            () =>
            {
                // Render targets have Y pointing down, world drawing has it pointing up.
                handle.SetTransform(new Matrix3x2(1f, 0f, 0f, -1f, 0f, target.Size.Y));
                handle.DrawTextureRect(source, Box2.FromDimensions(Vector2.Zero, target.Size));
            },
            Color.Black);
        handle.SetTransform(Matrix3x2.Identity);
    }
}
