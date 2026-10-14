namespace StarEcs.Physics.Tests.World;

[Archetype]
internal partial struct TestShip;

[Archetype]
internal partial struct TestRock;

[Archetype]
internal partial struct TestWall;

[Archetype]
internal partial struct TestDebris;

[Archetype]
internal partial struct TestShot;

[ComponentOf<TestShip>]
[ComponentOf<TestRock>]
[ComponentOf<TestWall>]
[ComponentOf<TestDebris>]
[ComponentOf<TestShot>]
internal struct TestPose : IPhysicsComponent<TestPose, Transform2D>
{
    public Transform2D Value;

    public static ref Transform2D Data(ref TestPose component) => ref component.Value;
}

[ComponentOf<TestShip>]
[ComponentOf<TestRock>]
[ComponentOf<TestDebris>]
[ComponentOf<TestShot>]
internal struct TestMotion : IPhysicsComponent<TestMotion, Velocity2D>
{
    public Velocity2D Value;

    public static ref Velocity2D Data(ref TestMotion component) => ref component.Value;
}

[ComponentOf<TestShip>]
[ComponentOf<TestRock>]
internal struct TestMass : IPhysicsComponent<TestMass, Body2D>
{
    public Body2D Value;

    public static ref Body2D Data(ref TestMass component) => ref component.Value;
}

[ComponentOf<TestShip>]
[ComponentOf<TestRock>]
[ComponentOf<TestWall>]
internal struct TestShape : IPhysicsComponent<TestShape, Collider2D>
{
    public Collider2D Value;

    public static ref Collider2D Data(ref TestShape component) => ref component.Value;
}

[ComponentOf<TestShot>]
internal struct TestCast : IPhysicsComponent<TestCast, Caster2D>
{
    public Caster2D Value;

    public static ref Caster2D Data(ref TestCast component) => ref component.Value;
}
