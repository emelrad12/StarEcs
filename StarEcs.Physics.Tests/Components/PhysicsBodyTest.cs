using System.Numerics;

namespace StarEcs.Physics.Tests.Components;

[TestClass]
public sealed class PhysicsBodyTest
{
    private const float Tolerance = 1e-5f;

    private readonly Body2D _body = new() { Mass = 2, Inertia = 4 };
    private readonly Transform2D _transform = new();

    [TestMethod]
    public void GetWorldCenter_RotatedBody_RotatesLocalCenter()
    {
        Vector2 center = PhysicsBody.GetWorldCenter(new Body2D { LocalCenter = new(1, 0) }, new Transform2D { Position = new(10, 0), Rotation = MathF.PI / 2 });

        Assert.AreEqual(10f, center.X, Tolerance);
        Assert.AreEqual(1f, center.Y, Tolerance);
    }

    [TestMethod]
    public void ApplyLinearImpulse_OffCenter_ChangesLinearAndAngularVelocity()
    {
        Velocity2D velocity = new();

        PhysicsBody.ApplyLinearImpulse(ref velocity, _body, _transform, new(0, 2), new(1, 0));

        Assert.AreEqual(new Vector2(0, 1), velocity.Linear);
        Assert.AreEqual(0.5f, velocity.Angular, Tolerance);
    }

    [TestMethod]
    public void ApplyLinearImpulseToCenter_ChangesOnlyLinearVelocity()
    {
        Velocity2D velocity = new();

        PhysicsBody.ApplyLinearImpulseToCenter(ref velocity, _body, new(4, 0));

        Assert.AreEqual(new Vector2(2, 0), velocity.Linear);
        Assert.AreEqual(0f, velocity.Angular);
    }

    [TestMethod]
    public void ApplyAngularImpulse_ZeroInertia_HasNoEffect()
    {
        Velocity2D velocity = new();

        PhysicsBody.ApplyAngularImpulse(ref velocity, new Body2D { Mass = 1 }, 5);

        Assert.AreEqual(0f, velocity.Angular);
    }

    [TestMethod]
    public void ApplyAngularImpulse_PositiveInertia_ChangesAngularVelocityByImpulseOverInertia()
    {
        Velocity2D velocity = new();

        PhysicsBody.ApplyAngularImpulse(ref velocity, _body, 2);

        Assert.AreEqual(0.5f, velocity.Angular, Tolerance);
    }

    [TestMethod]
    public void ApplyForce_OffCenter_AccumulatesForceAndTorque()
    {
        Body2D body = _body;

        PhysicsBody.ApplyForce(ref body, _transform, new(0, 3), new(2, 0));
        PhysicsBody.ApplyForce(ref body, _transform, new(0, 3), new(2, 0));

        Assert.AreEqual(new Vector2(0, 6), body.Force);
        Assert.AreEqual(12f, body.Torque, Tolerance);
    }

    [TestMethod]
    public void ApplyForceToCenter_AccumulatesForce()
    {
        Body2D body = _body;

        PhysicsBody.ApplyForceToCenter(ref body, new(1, 2));
        PhysicsBody.ApplyForceToCenter(ref body, new(1, 2));

        Assert.AreEqual(new Vector2(2, 4), body.Force);
        Assert.AreEqual(0f, body.Torque);
    }

    [TestMethod]
    public void ApplyTorque_AccumulatesTorque()
    {
        Body2D body = _body;

        PhysicsBody.ApplyTorque(ref body, 1.5f);
        PhysicsBody.ApplyTorque(ref body, 1.5f);

        Assert.AreEqual(3f, body.Torque);
    }
}
