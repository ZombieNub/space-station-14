using Robust.Shared.Input;

namespace Content.Shared._Starlight.Input;

[KeyFunctions]
public sealed class CMKeyFunctions
{
    public static readonly BoundKeyFunction SLInteractWithOtherHand = "SLInteractWithOtherHand"; // Prefixes changed from RMC to SL to allow rebinds without affecting RMC or vice versa
    public static readonly BoundKeyFunction SLToggleFirstPerson = "SLToggleFirstPerson";
    public static readonly BoundKeyFunction SLFirstPersonFreeCursor = "SLFirstPersonFreeCursor";
}
