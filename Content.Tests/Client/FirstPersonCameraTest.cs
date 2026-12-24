using System.Numerics;
using Content.Client._Starlight.FirstPerson;
using NUnit.Framework;
using Robust.Shared.Maths;

namespace Content.Tests.Client;

[TestFixture]
[TestOf(typeof(FirstPersonCamera))]
public sealed class FirstPersonCameraTest
{
    private static readonly Vector2 Size = new(800, 600);

    private static FirstPersonCamera Camera(double degrees = 0, float slope = 0f, Vector2 position = default)
        => new(position, Angle.FromDegrees(degrees), slope, Size, 90f);

    [Test]
    public void LooksAlongYaw()
    {
        // Same convention as movement: zero is north and angles go counterclockwise.
        Assert.That(Camera().Forward, Is.EqualTo(new Vector2(0, 1)).Using<Vector2>((a, b) => a.EqualsApprox(b)));
        Assert.That(Camera(90).Forward, Is.EqualTo(new Vector2(-1, 0)).Using<Vector2>((a, b) => a.EqualsApprox(b)));
        Assert.That(Camera().Right, Is.EqualTo(new Vector2(1, 0)).Using<Vector2>((a, b) => a.EqualsApprox(b)));
    }

    [Test]
    [TestCase(0, 0f)]
    [TestCase(33, -0.5f)]
    [TestCase(200, 0.8f)]
    public void ProjectionRoundTrip(double yaw, float slope)
    {
        var camera = Camera(yaw, slope, new Vector2(3, -7));
        var world = camera.RayPoint(0.4f, 5f);

        Assert.That(camera.TryProject(world, camera.CenterHeight(5f), out var screen));
        // The height of the center ray always ends up in the middle row.
        Assert.That(screen.Y, Is.EqualTo(300f).Within(0.01f));
        Assert.That(camera.ColumnToLateral(screen.X), Is.EqualTo(0.4f).Within(0.001f));
        Assert.That(camera.RayPoint(camera.ColumnToLateral(screen.X), 5f).EqualsApprox(world, 0.001));
    }

    [Test]
    public void BehindCameraIsNotProjected()
        => Assert.That(Camera().TryProject(new Vector2(0, -1), 0.5f, out _), Is.False);

    [Test]
    public void RayHitsSegment()
    {
        var a = new Vector2(-1, 4);
        var b = new Vector2(3, 4);
        Assert.That(FirstPersonCamera.TryIntersect(a, b, 0f, out var along, out var depth));
        Assert.That(along, Is.EqualTo(0.25f).Within(0.0001f));
        Assert.That(depth, Is.EqualTo(4f).Within(0.0001f));

        Assert.That(FirstPersonCamera.TryIntersect(a, b, -0.5f, out _, out _), Is.False, "Passes to the left");
        Assert.That(FirstPersonCamera.TryIntersect(-a, -b, 0f, out _, out _), Is.False, "Behind the camera");
        Assert.That(FirstPersonCamera.TryIntersect(new(0, 1), new(0, 2), 0f, out _, out _), Is.False, "Seen edge-on");
    }

    [Test]
    public void ColumnsAreClipped()
    {
        var camera = Camera();

        // 90 degrees of view: at a depth of 4 exactly 8 tiles fit.
        Assert.That(camera.TryGetColumns(new(-4, 4), new(4, 4), 2, 400, out var first, out var last));
        Assert.That((first, last), Is.EqualTo((0, 399)));

        // Starts behind the camera and ends in front of it, on the right.
        Assert.That(camera.TryGetColumns(new(1, -1), new(1, 2), 2, 400, out first, out last));
        Assert.That(first, Is.EqualTo(300).Within(1));
        Assert.That(last, Is.EqualTo(399));

        Assert.That(camera.TryGetColumns(new(-1, -1), new(1, -1), 2, 400, out _, out _), Is.False);
        Assert.That(camera.TryGetColumns(new(9, 4), new(10, 4), 2, 400, out _, out _), Is.False);
    }

    [Test]
    public void ChangingGridKeepsWorldDirection()
    {
        var yaw = Angle.FromDegrees(30);
        var oldGrid = Angle.FromDegrees(100);
        var newGrid = Angle.FromDegrees(-45);
        var rebased = FirstPersonCamera.RebaseYaw(yaw, oldGrid, newGrid);
        Assert.That(Angle.ShortestDistance(rebased + newGrid, yaw + oldGrid).Theta, Is.EqualTo(0).Within(0.0001));
    }
}
