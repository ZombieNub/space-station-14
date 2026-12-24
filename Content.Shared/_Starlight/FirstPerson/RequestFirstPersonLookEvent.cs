using Robust.Shared.Serialization;

namespace Content.Shared._Starlight.FirstPerson;

/// <summary>
/// Predicted request from a client in first-person view to point its camera, and so its movement, at an arbitrary angle.
/// </summary>
[Serializable, NetSerializable]
public sealed class RequestFirstPersonLookEvent(Angle rotation, NetEntity relativeEntity) : EntityEventArgs
{
    /// <summary>
    /// Camera rotation relative to <see cref="RelativeEntity"/>.
    /// </summary>
    public readonly Angle Rotation = rotation;

    /// <summary>
    /// The grid or map the angle was measured against. The request is dropped if the mover has since changed grids.
    /// </summary>
    public readonly NetEntity RelativeEntity = relativeEntity;
}
