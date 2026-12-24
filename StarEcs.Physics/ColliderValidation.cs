namespace StarEcs.Physics;

/// <summary>
/// Checks that every archetype of bodies has a whole collider or none. The queries that move colliding bodies would pass over a partial one for what it lacks,
/// and the others for what it has, so its entities would silently stand still.
/// </summary>
internal static class ColliderValidation
{
    /// <summary>Throws <see cref="InvalidOperationException"/> listing every archetype of the initialized StarEcs schema that has only a part of a collider.</summary>
    internal static void ThrowIfSchemaHasPartial() => ThrowIfAnyPartial(Ecs.Archetypes.Select(archetype => (archetype, Ecs.GetComponents(archetype))));

    /// <summary>Throws <see cref="InvalidOperationException"/> listing every one of these archetypes that has only a part of a collider.</summary>
    internal static void ThrowIfAnyPartial(IEnumerable<(Type Archetype, IReadOnlyList<Type> Components)> archetypes)
    {
        var problems = new List<string>();
        foreach ((Type archetype, IReadOnlyList<Type> components) in archetypes)
        {
            if (FindProblem(components) is { } problem) problems.Add($"{archetype.FullName} {problem}");
        }

        if (problems.Count > 0) throw new InvalidOperationException($"The physics cannot step this schema:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
    }

    /// <summary>
    /// What is wrong with the collider of an archetype with these components, or null if it has a whole one or none, or is no body. Every body has a position,
    /// so what has none may keep a shape or a filter for a use of its own.
    /// </summary>
    private static string? FindProblem(IReadOnlyList<Type> components)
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
