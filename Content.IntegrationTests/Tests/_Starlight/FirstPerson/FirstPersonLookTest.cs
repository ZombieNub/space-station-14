#nullable enable
using System.Numerics;
using Content.IntegrationTests.Tests.Movement;
using Content.Shared._Starlight.FirstPerson;
using Content.Shared.CCVar;
using Content.Shared.Movement.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Starlight.FirstPerson;

[TestFixture]
[TestOf(typeof(RequestFirstPersonLookEvent))]
public sealed class FirstPersonLookTest : MovementTest
{
    private InputMoverComponent Mover => SEntMan.GetComponent<InputMoverComponent>(SPlayer);

    private async Task Look(Angle angle, NetEntity? relative = null)
    {
        relative ??= SEntMan.GetNetEntity(Mover.RelativeEntity!.Value);
        await Client.WaitPost(() => CEntMan.RaisePredictiveEvent(new RequestFirstPersonLookEvent(angle, relative.Value)));
        await RunTicks(5);
    }

    [Test]
    public async Task ForwardFollowsLook()
    {
        // Clockwise by 90 degrees, so that forward is towards positive X.
        await Look(Angle.FromDegrees(-90));
        Assert.That(Angle.ShortestDistance(Mover.RelativeRotation, Angle.FromDegrees(-90)).Theta, Is.EqualTo(0).Within(0.001));

        var before = SEntMan.System<SharedTransformSystem>().GetWorldPosition(SPlayer);
        await SetMovementKey(DirectionFlag.North, BoundKeyState.Down);
        await RunTicks(15);
        await SetMovementKey(DirectionFlag.North, BoundKeyState.Up);
        await RunTicks(5);

        var moved = SEntMan.System<SharedTransformSystem>().GetWorldPosition(SPlayer) - before;
        Assert.That(moved.X, Is.GreaterThan(0.5f));
        Assert.That(MathF.Abs(moved.Y), Is.LessThan(0.1f));
    }

    [Test]
    public async Task OnlyRotatesSender()
    {
        var other = await SpawnEntity("MobHuman", SEntMan.GetCoordinates(PlayerCoords).Offset(new Vector2(1, 0)));
        // Mobs only get this once somebody controls them.
        await Server.WaitPost(() => SEntMan.EnsureComponent<InputMoverComponent>(other));
        await RunTicks(5);
        var before = SEntMan.GetComponent<InputMoverComponent>(other).RelativeRotation;

        await Look(Angle.FromDegrees(37));

        Assert.That(Mover.RelativeRotation.Degrees, Is.EqualTo(37).Within(0.1));
        Assert.That(SEntMan.GetComponent<InputMoverComponent>(other).RelativeRotation, Is.EqualTo(before));
    }

    [Test]
    public async Task RejectsBadRequests()
    {
        var before = Mover.RelativeRotation;

        await Look(new Angle(double.NaN));
        Assert.That(Mover.RelativeRotation, Is.EqualTo(before));

        await Look(new Angle(double.PositiveInfinity));
        Assert.That(Mover.RelativeRotation, Is.EqualTo(before));

        // Measured against something the player is not standing on.
        await Look(Angle.FromDegrees(37), SEntMan.GetNetEntity(SPlayer));
        Assert.That(Mover.RelativeRotation, Is.EqualTo(before));

        await Server.WaitPost(() => Server.CfgMan.SetCVar(CCVars.CameraRotationLocked, true));
        await RunTicks(5);
        await Look(Angle.FromDegrees(37));
        Assert.That(Mover.RelativeRotation, Is.EqualTo(before));
        await Server.WaitPost(() => Server.CfgMan.SetCVar(CCVars.CameraRotationLocked, false));
    }
}
