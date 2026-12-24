using Content.Client._Starlight.FirstPerson;
using Robust.Client.Graphics;

// ReSharper disable CheckNamespace
namespace Content.Client.Viewport;

public sealed partial class ScalingViewport
{
    /// <summary>
    /// The first-person renderer, if it is currently in charge of this viewport.
    /// </summary>
    internal FirstPersonSystem? FirstPerson
        => _entityManager.TrySystem(out FirstPersonSystem? system) && system.Controls(this) ? system : null;

    private void DrawFirstPerson(IRenderHandle handle, FirstPersonSystem firstPerson)
    {
        var bounds = UIBox2i.FromDimensions(GlobalPixelPosition, PixelSize);
        _viewport!.RenderScreenOverlaysBelow(handle, this, bounds);
        firstPerson.Draw(handle.DrawingHandleScreen, PixelSize);
        _viewport.RenderScreenOverlaysAbove(handle, this, bounds);
    }
}
