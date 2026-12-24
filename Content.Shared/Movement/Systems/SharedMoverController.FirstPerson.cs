using Content.Shared._Starlight.FirstPerson;

namespace Content.Shared.Movement.Systems;

// Starlight
public abstract partial class SharedMoverController
{
    private void InitializeFirstPerson()
        => SubscribeAllEvent<RequestFirstPersonLookEvent>(OnFirstPersonLook);

    private void OnFirstPersonLook(RequestFirstPersonLookEvent msg, EntitySessionEventArgs args)
    {
        if (CameraRotationLocked
            || !double.IsFinite(msg.Rotation.Theta)
            || args.SenderSession.AttachedEntity is not { } uid
            || !MoverQuery.TryGetComponent(uid, out var mover)
            || !TryGetEntity(msg.RelativeEntity, out var relative)
            || mover.RelativeEntity != relative)
            return;

        // Set both so that the camera does not lerp behind the mouse.
        var rotation = msg.Rotation.Reduced().FlipPositive();
        mover.RelativeRotation = rotation;
        mover.TargetRelativeRotation = rotation;
        Dirty(uid, mover);
    }
}
