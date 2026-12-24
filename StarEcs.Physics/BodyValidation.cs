namespace StarEcs.Physics;

/// <summary>
/// Checks that every archetype of bodies has a whole body, and a whole collider or none. The queries that move, index and cast bodies each name the components they
/// need, so they would pass over a body that lacks one, and its entities would silently stand still or be hit by nothing.
/// </summary>
internal static class BodyValidation
{
    private static readonly Type[] RigidParts = ComponentsOf(typeof(RigidBody)), ParticleParts = ComponentsOf(typeof(Particle)), ImmovableParts = ComponentsOf(typeof(ImmovableBody));

    /// <summary>The components that only a rigid body has, so one of them is enough to tell that an archetype is meant to be one.</summary>
    private static readonly Type[] RigidOnlyParts = [.. RigidParts.Except(ParticleParts).Except(ImmovableParts)];

    /// <summary>Throws <see cref="InvalidOperationException"/> listing every archetype of the initialized StarEcs schema that has only a part of a body or collider.</summary>
    internal static void ThrowIfSchemaHasPartial() => ThrowIfAnyPartial(Ecs.Archetypes.Select(archetype => (archetype, Ecs.GetComponents(archetype))));

    /// <summary>Throws <see cref="InvalidOperationException"/> listing every one of these archetypes that has only a part of a body or collider.</summary>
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
    /// What is wrong with the body of an archetype with these components, or null if it has a whole one or is no body. Every body has a position, so what has none
    /// may keep any other component for a use of its own. Beyond that, a <see cref="ParticleComponent"/> makes a particle, a component that only rigid bodies have
    /// or a shape that has a velocity makes a rigid body, and any other shape makes an immovable body.
    /// </summary>
    private static string? FindProblem(IReadOnlyList<Type> components)
    {
        if (!components.Contains(typeof(PositionComponent))) return null;

        bool shape = components.Contains(typeof(ShapeComponent)), particle = components.Contains(typeof(ParticleComponent)), filter = components.Contains(typeof(CollisionFilterComponent));
        if (shape && particle)
            return $"has both {nameof(ShapeComponent)} and {nameof(ParticleComponent)}. A particle collides as its own sphere: give it {nameof(ParticleCollider)}, not {nameof(Collider)}.";
        if (shape && !filter) return $"has {nameof(ShapeComponent)} but no {nameof(CollisionFilterComponent)}. Give it the group {nameof(Collider)}, which has both.";
        if (filter && !shape && !particle) return $"has {nameof(CollisionFilterComponent)} but no {nameof(ShapeComponent)}. Give it the group {nameof(Collider)}, which has both.";

        if (particle)
        {
            if (!RigidParts.Except(components).Any())
                return $"has {nameof(ParticleComponent)} and all of {nameof(RigidBody)}, so it would move twice a tick. Give it only one of the groups {nameof(RigidBody)} and {nameof(Particle)}.";
            return FindMissing(typeof(ParticleComponent), nameof(Particle), ParticleParts, components);
        }

        if (RigidOnlyParts.FirstOrDefault(components.Contains) is { } rigidPart) return FindMissing(rigidPart, nameof(RigidBody), RigidParts, components);
        if (!shape) return null;
        return components.Contains(typeof(LinearVelocityComponent))
            ? FindMissing(typeof(ShapeComponent), nameof(RigidBody), RigidParts, components)
            : FindMissing(typeof(ShapeComponent), nameof(ImmovableBody), ImmovableParts, components);
    }

    /// <summary>Says which <paramref name="parts"/> of a body's <paramref name="group"/> are not among <paramref name="components"/>, or null when all are.</summary>
    private static string? FindMissing(Type given, string group, Type[] parts, IReadOnlyList<Type> components)
    {
        string[] missing = [.. parts.Except(components).Select(part => part.Name)];
        return missing.Length == 0 ? null : $"has {given.Name} but no {string.Join(", ", missing)}. Give it the group {group}, which has every component of such a body.";
    }

    private static Type[] ComponentsOf(Type group) =>
        [.. group.GetCustomAttributes(typeof(WithComponentAttribute), false).Cast<WithComponentAttribute>().SelectMany(attribute => attribute.Components)];
}
