namespace StarEcs.Physics;

/// <summary>
/// Checks that every archetype of bodies has a whole body, a whole collider or none, and the <see cref="Held"/> tag exactly if it is a rigid body. The queries
/// that move, index and cast bodies each name the components they need, so they would pass over a body that lacks one, and its entities would silently stand still
/// or be hit by nothing. Only those of rigid bodies leave held ones out, and whatever reaches a rigid body asks whether it is held.
/// </summary>
internal static class BodyValidation
{
    private static readonly Type[] RigidParts = ComponentsOf(typeof(RigidBody)), ParticleParts = ComponentsOf(typeof(Particle)), ImmovableParts = ComponentsOf(typeof(ImmovableBody));

    /// <summary>The components that only a rigid body has, so one of them is enough to tell that an archetype is meant to be one.</summary>
    private static readonly Type[] RigidOnlyParts = [.. RigidParts.Except(ParticleParts).Except(ImmovableParts)];

    /// <summary>Throws <see cref="InvalidOperationException"/> listing every archetype of the initialized StarEcs schema whose body is not one the step can take.</summary>
    internal static void ThrowIfSchemaHasPartial() =>
        ThrowIfAnyPartial(Ecs.Archetypes.Select(archetype => (archetype, (IReadOnlyList<Type>)[.. Ecs.GetComponents(archetype), .. Ecs.GetTags(archetype)])));

    /// <summary>
    /// Throws <see cref="InvalidOperationException"/> listing every one of these archetypes, each with the components and tags it declares, that has only a part of
    /// a body or collider, has the <see cref="Held"/> tag without being a rigid body, or is a rigid body without the tag.
    /// </summary>
    internal static void ThrowIfAnyPartial(IEnumerable<(Type Archetype, IReadOnlyList<Type> Declared)> archetypes)
    {
        var problems = new List<string>();
        foreach ((Type archetype, IReadOnlyList<Type> declared) in archetypes)
        {
            if ((FindProblem(declared) ?? FindHeldProblem(declared)) is { } problem) problems.Add($"{archetype.FullName} {problem}");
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

    /// <summary>What is wrong with the tags of a body that has these components and tags, or null if it is a rigid body with the <see cref="Held"/> tag or neither.</summary>
    private static string? FindHeldProblem(IReadOnlyList<Type> declared)
    {
        bool isRigid = !RigidParts.Except(declared).Any();
        if (!declared.Contains(typeof(PositionComponent)) || isRigid == declared.Contains(typeof(Held))) return null;
        return isRigid
            ? $"has every component of a {nameof(RigidBody)} but not the tag {nameof(Held)}. Give it the group {nameof(RigidBody)}, which has the tag too."
            : $"has the tag {nameof(Held)} but is no {nameof(RigidBody)}. Only a rigid body can be held, and the group gives it the tag.";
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
