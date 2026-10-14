using System.Numerics;
using StarEcs.Physics.Tests.Geometry;

namespace StarEcs.Physics.Tests.Solver;

[TestClass]
public sealed class SoftStepSolverTest
{
    private const float Slop = 0.005f;

    private readonly SolverScenario _scenario = new();

    private static readonly Shape2D Ball = Shape2D.Circle(0.5f);
    private static readonly Shape2D Crate = Shape2D.Polygon(TestOutlines.Box(0.5f, 0.5f));
    private static readonly Shape2D Ground = Shape2D.Polygon(TestOutlines.Box(10, 0.5f));

    [TestMethod]
    public void Solve_HeadOnEqualMasses_ConservesLinearMomentum()
    {
        var a = _scenario.Add(Ball, new(-2, 0), new(5, 0));
        var b = _scenario.Add(Ball, new(2, 0), new(-5, 0));

        for (var step = 0; step < 60; step++)
        {
            _scenario.Step();
            Vector2 momentum = _scenario.Body(a).LinearVelocity + _scenario.Body(b).LinearVelocity;
            Assert.AreEqual(0f, momentum.Length(), 1e-3f, $"Momentum drifted at step {step}.");
        }

        Assert.AreEqual(0f, _scenario.Body(a).LinearVelocity.X, 0.1f);
        Assert.IsGreaterThanOrEqualTo(-0.01f, _scenario.Separation(a, b));
    }

    [TestMethod]
    public void Solve_RestitutionOne_EqualBodiesExchangeVelocities()
    {
        var a = _scenario.Add(Ball, new(-2, 0), new(5, 0), restitution: 1);
        var b = _scenario.Add(Ball, new(0, 0), restitution: 1);

        _scenario.Run(60);

        Assert.AreEqual(0f, _scenario.Body(a).LinearVelocity.X, 0.05f);
        Assert.AreEqual(5f, _scenario.Body(b).LinearVelocity.X, 0.05f);
    }

    [TestMethod]
    public void Solve_ApproachBelowRestitutionThreshold_DoesNotBounce()
    {
        var a = _scenario.Add(Ball, new(-1.05f, 0), new(0.5f, 0), restitution: 1);
        var b = _scenario.Add(Ball, new(0, 0), restitution: 1);

        _scenario.Run(60);

        Assert.IsGreaterThan(0.2f, _scenario.Body(a).LinearVelocity.X);
        Assert.AreEqual(_scenario.Body(a).LinearVelocity.X, _scenario.Body(b).LinearVelocity.X, 0.01f);
    }

    [TestMethod]
    public void Solve_BodiesPressedTogether_SettleWithinLinearSlop()
    {
        var ground = _scenario.AddStatic(Ground, new(0, -0.5f));
        var crate = _scenario.Add(Crate, new(0, 0.5f), inertia: 1 / 6f);

        _scenario.Run(120, gravity: 10);

        Assert.IsLessThan(Slop, -_scenario.Separation(ground, crate));
        Assert.AreEqual(0f, _scenario.Body(crate).LinearVelocity.Length(), 0.01f);
    }

    [TestMethod]
    public void Solve_ThousandToOneMassRatio_StaysStableWithoutPenetration()
    {
        var ground = _scenario.AddStatic(Ground, new(0, -0.5f));
        var light = _scenario.Add(Crate, new(0, 0.5f), inertia: 1 / 6f);
        var heavy = _scenario.Add(Crate, new(0, 1.5f), mass: 1000, inertia: 1000 / 6f);

        _scenario.Run(300, gravity: 10);

        Assert.IsLessThan(0.1f, -_scenario.Separation(ground, light));
        Assert.IsLessThan(0.1f, -_scenario.Separation(light, heavy));
        Assert.AreEqual(0f, _scenario.Body(heavy).LinearVelocity.Length(), 0.05f);
    }

    [TestMethod]
    public void Solve_DynamicAgainstStatic_StaticNeverMoves()
    {
        var wall = _scenario.AddStatic(Crate, new(0, 0));
        var ball = _scenario.Add(Ball, new(-2, 0.2f), new(5, 0), restitution: 0.5f);

        _scenario.Run(60);

        Assert.AreEqual(Vector2.Zero, _scenario.Body(wall).StartCenter);
        Assert.AreEqual(Vector2.Zero, _scenario.Body(wall).LinearVelocity);
        Assert.IsLessThan(0f, _scenario.Body(ball).LinearVelocity.X);
    }

    [TestMethod]
    public void Solve_ZeroInertia_ContactsNeverChangeAngularVelocity()
    {
        _scenario.AddStatic(Shape2D.Polygon(TestOutlines.Box(0.25f, 0.25f)), new(0.6f, -1));
        var crate = _scenario.Add(Crate, new(0, 0), new(0, -5), inertia: 0);

        _scenario.Run(60);

        Assert.AreEqual(0f, _scenario.Body(crate).AngularVelocity);
        Assert.AreEqual(0f, _scenario.Body(crate).StartAngle);
        Assert.IsGreaterThan(-0.3f, _scenario.Body(crate).StartCenter.Y);
    }

    [TestMethod]
    public void Solve_Friction_SlowsTangentialSliding()
    {
        SolverScenario frictionless = new();
        frictionless.AddStatic(Ground, new(0, -0.5f));
        var gliding = frictionless.Add(Crate, new(0, 0.5f), new(5, 0), inertia: 1 / 6f);
        _scenario.AddStatic(Ground, new(0, -0.5f), friction: 0.5f);
        var sliding = _scenario.Add(Crate, new(0, 0.5f), new(5, 0), inertia: 1 / 6f, friction: 0.5f);

        frictionless.Run(30, gravity: 10);
        _scenario.Run(30, gravity: 10);

        Assert.AreEqual(5f, frictionless.Body(gliding).LinearVelocity.X, 0.01f);
        Assert.AreEqual(2.5f, _scenario.Body(sliding).LinearVelocity.X, 0.3f);
    }

    [TestMethod]
    public void Solve_OverflowConstraints_AreStillSolved()
    {
        Shape2D pellet = Shape2D.Circle(0.2f);
        var hub = _scenario.Add(Shape2D.Circle(1), Vector2.Zero, mass: 100, inertia: 50);
        var spokes = GraphColoring.MaxColors + 4;
        var pellets = new int[spokes];
        for (var index = 0; index < spokes; index++)
        {
            Vector2 direction = new(MathF.Cos(2 * MathF.PI * index / spokes), MathF.Sin(2 * MathF.PI * index / spokes));
            pellets[index] = _scenario.Add(pellet, 1.25f * direction, -2 * direction, mass: 0.1f, inertia: 0.002f);
        }

        _scenario.Run(30);

        Assert.IsGreaterThan(GraphColoring.MaxColors, _scenario.LargestContactCount);
        foreach (var pelletIndex in pellets)
        {
            Assert.IsGreaterThanOrEqualTo(-0.02f, _scenario.Separation(hub, pelletIndex), "A pellet sank into the hub.");
        }
    }

    [TestMethod]
    public void Solve_SeparatingSpeculativeContact_AppliesNoImpulse()
    {
        var a = _scenario.Add(Ball, new(0, 0), new(-0.5f, 0));
        var b = _scenario.Add(Ball, new(1.03f, 0), new(0.5f, 0));

        _scenario.Step();

        Assert.AreEqual(1, _scenario.LastContactCount);
        Assert.AreEqual(-0.5f, _scenario.Body(a).LinearVelocity.X, 1e-6f);
        Assert.AreEqual(0.5f, _scenario.Body(b).LinearVelocity.X, 1e-6f);
    }

    [TestMethod]
    public void Solve_FastApproachWithinSpeculativeDistance_StopsAtContact()
    {
        var wall = _scenario.AddStatic(Crate, new(0.5f, 0));
        var ball = _scenario.Add(Ball, new(-1, 0), new(60, 0));

        _scenario.Step();

        Assert.IsGreaterThanOrEqualTo(-Slop, _scenario.Separation(wall, ball));
        Assert.IsLessThan(60f, _scenario.Body(ball).LinearVelocity.X);
        Assert.IsGreaterThan(-0.6f, _scenario.Body(ball).StartCenter.X);
    }
}

/// <summary>
/// Drives the solver like a tiny world: exhaustive narrowphase over every body pair, the contact cache, coloring, solving and position updates.
/// Only meant for the handful of bodies in these scenarios.
/// </summary>
internal sealed class SolverScenario
{
    private const float TimeStep = 1 / 60f;

    private readonly List<Shape2D> _shapes = [];
    private readonly List<float> _friction = [];
    private readonly List<float> _restitution = [];
    private readonly List<float> _masses = [];
    private SolverBody[] _bodies = new SolverBody[8];
    private readonly ContactCache _cache = new();
    private readonly GraphColoring _coloring = new();
    private readonly SoftStepSolver _solver = new();
    private readonly ResolvedSettings _settings = new PhysicsSettings().Resolve();

    internal int LastContactCount { get; private set; }

    internal int LargestContactCount { get; private set; }

    internal int Add(Shape2D shape, Vector2 center, Vector2 velocity = default, float mass = 1, float inertia = 1, float friction = 0, float restitution = 0) =>
        Add(shape, new SolverBody
        {
            StartCenter = center,
            LinearVelocity = velocity,
            InverseMass = 1 / mass,
            InverseInertia = inertia > 0 ? 1 / inertia : 0,
        }, mass, friction, restitution);

    internal int AddStatic(Shape2D shape, Vector2 center, float friction = 0) => Add(shape, new SolverBody { StartCenter = center, IsStatic = true }, 0, friction, 0);

    internal ref SolverBody Body(int index) => ref _bodies[index];

    internal void Run(int steps, float gravity = 0)
    {
        for (var step = 0; step < steps; step++)
        {
            Step(gravity);
        }
    }

    internal void Step(float gravity = 0)
    {
        for (var index = 0; index < _shapes.Count; index++)
        {
            _bodies[index].Force = new(0, -gravity * _masses[index]);
        }

        List<Contact> contacts = [];
        for (var first = 0; first < _shapes.Count; first++)
        {
            for (var second = first + 1; second < _shapes.Count; second++)
            {
                if (_bodies[first].IsStatic && _bodies[second].IsStatic)
                {
                    continue;
                }

                var speculative = Narrowphase.PairSpeculativeDistance(_settings.SpeculativeDistance, _bodies[first].LinearVelocity, _bodies[second].LinearVelocity, TimeStep);
                for (var partA = 0; partA < _shapes[first].PartCount; partA++)
                {
                    for (var partB = 0; partB < _shapes[second].PartCount; partB++)
                    {
                        contacts.Add(new Contact
                        {
                            Key = new(new(0, first, 1), partA, new(0, second, 1), partB),
                            Manifold = Narrowphase.Collide(_shapes[first], partA, PoseOf(first), _shapes[second], partB, PoseOf(second), speculative, _settings.LinearSlop),
                            AllowWarmStart = true,
                            BodyA = first,
                            BodyB = second,
                            Friction = MathF.Sqrt(_friction[first] * _friction[second]),
                            Restitution = MathF.Max(_restitution[first], _restitution[second]),
                        });
                    }
                }
            }
        }

        contacts.ToArray().CopyTo(_cache.BeginStep(contacts.Count));
        _cache.Update(_settings.LinearSlop);
        Span<Contact> current = _cache.Current;
        LastContactCount = current.Length;
        LargestContactCount = Math.Max(LargestContactCount, current.Length);

        SolverContext context = SolverContext.Create(_settings, TimeStep);
        var constraints = new ContactConstraint[current.Length];
        var pairs = new ConstraintBodies[current.Length];
        for (var index = 0; index < current.Length; index++)
        {
            SoftStepSolver.Prepare(current[index], _bodies, context, out constraints[index]);
            pairs[index] = new(current[index].BodyA, current[index].BodyB);
        }

        _coloring.Assign(pairs, _bodies.Take(_shapes.Count).Select(body => body.IsStatic).ToArray());
        _solver.Solve(_bodies, _shapes.Count, constraints, _coloring, context, new SequentialPhaseRunner());
        for (var index = 0; index < current.Length; index++)
        {
            SoftStepSolver.StoreImpulses(constraints[index], ref current[index].Manifold);
        }

        _cache.EndStep();
        for (var index = 0; index < _shapes.Count; index++)
        {
            MotionIntegrator.FinishStep(ref _bodies[index]);
        }
    }

    internal float Separation(int first, int second)
    {
        var separation = float.MaxValue;
        for (var partA = 0; partA < _shapes[first].PartCount; partA++)
        {
            for (var partB = 0; partB < _shapes[second].PartCount; partB++)
            {
                Manifold manifold = Narrowphase.Collide(_shapes[first], partA, PoseOf(first), _shapes[second], partB, PoseOf(second), 1, _settings.LinearSlop);
                for (var point = 0; point < manifold.PointCount; point++)
                {
                    separation = MathF.Min(separation, manifold.Points[point].Separation);
                }
            }
        }

        return separation;
    }

    private int Add(Shape2D shape, SolverBody body, float mass, float friction, float restitution)
    {
        if (_shapes.Count == _bodies.Length)
        {
            Array.Resize(ref _bodies, 2 * _bodies.Length);
        }

        _bodies[_shapes.Count] = body;
        _shapes.Add(shape);
        _masses.Add(mass);
        _friction.Add(friction);
        _restitution.Add(restitution);
        return _shapes.Count - 1;
    }

    private Pose PoseOf(int index) => new(_bodies[index].CurrentOrigin, Rotation.FromAngle(_bodies[index].StartAngle + _bodies[index].DeltaAngle));
}
