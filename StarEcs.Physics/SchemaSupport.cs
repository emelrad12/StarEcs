namespace StarEcs.Physics;

/// <summary>
/// Which forms of the step's queries the schema can run. StarEcs throws when a query's <c>[Without]</c> or tag filter names something no archetype in the
/// schema has, so a schema that declares no body of some kind needs other forms: a body kind nobody declares is nothing to do, not an error.
/// </summary>
/// <param name="AnyLinearVelocity">
/// Whether some archetype has <see cref="LinearVelocityComponent"/>. If none has, the immovable bodies cannot be told apart by its absence, and are every
/// archetype with a shape.
/// </param>
/// <param name="AnyInterceptor">
/// Whether some archetype has the <see cref="Interceptor"/> tag. If none has, there are no interceptors, and every particle moves in the particle phase.
/// </param>
/// <param name="AnyCollisionFilter">
/// Whether some archetype has <see cref="CollisionFilterComponent"/>, which every collider has. If none has, nothing collides, and the bodies without a
/// collider are all of them.
/// </param>
internal readonly record struct SchemaSupport(bool AnyLinearVelocity, bool AnyInterceptor, bool AnyCollisionFilter)
{
    /// <summary>
    /// What a schema of archetypes with these components and tags supports. Throws <see cref="InvalidOperationException"/> listing every archetype of bodies that
    /// has only a part of a collider: the queries that move colliding bodies would pass it over for what it lacks, and the others for what it has, so its
    /// entities would silently stand still.
    /// </summary>
    internal static SchemaSupport Of(IEnumerable<(Type Archetype, IReadOnlyList<Type> Components, IReadOnlyList<Type> Tags)> archetypes)
    {
        bool anyLinearVelocity = false, anyInterceptor = false, anyCollisionFilter = false;
        var problems = new List<string>();
        foreach ((Type archetype, IReadOnlyList<Type> components, IReadOnlyList<Type> tags) in archetypes)
        {
            anyLinearVelocity |= components.Contains(typeof(LinearVelocityComponent));
            anyInterceptor |= tags.Contains(typeof(Interceptor));
            anyCollisionFilter |= components.Contains(typeof(CollisionFilterComponent));
            if (ColliderProblem(components) is { } problem) problems.Add($"{archetype.FullName} {problem}");
        }

        if (problems.Count > 0) throw new InvalidOperationException($"The physics cannot step this schema:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
        return new SchemaSupport(anyLinearVelocity, anyInterceptor, anyCollisionFilter);
    }

    /// <summary>What the initialized StarEcs schema supports.</summary>
    internal static SchemaSupport OfSchema() => Of(Ecs.Archetypes.Select(archetype => (archetype, Ecs.GetComponents(archetype), Ecs.GetTags(archetype))));

    /// <summary>
    /// What is wrong with the collider of an archetype with these components, or null if it has a whole one or none, or is no body. Every body has a position,
    /// so what has none may keep a shape or a filter for a use of its own.
    /// </summary>
    private static string? ColliderProblem(IReadOnlyList<Type> components)
    {
        if (!components.Contains(typeof(PositionComponent))) return null;

        bool shape = components.Contains(typeof(ShapeComponent)), particle = components.Contains(typeof(ParticleComponent)), filter = components.Contains(typeof(CollisionFilterComponent));
        if (shape && particle)
            return $"has both {nameof(ShapeComponent)} and {nameof(ParticleComponent)}. A particle collides as its own sphere: give it {nameof(ParticleCollider)}, not {nameof(Collider)}.";
        if (shape && !filter) return $"has {nameof(ShapeComponent)} but no {nameof(CollisionFilterComponent)}. Give it the group {nameof(Collider)}, which has both.";
        if (filter && !shape && !particle) return $"has {nameof(CollisionFilterComponent)} but no {nameof(ShapeComponent)}. Give it the group {nameof(Collider)}, which has both.";
        return null;
    }
}
