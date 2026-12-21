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
internal readonly record struct SchemaSupport(bool AnyLinearVelocity, bool AnyInterceptor)
{
    /// <summary>What a schema of archetypes with these components and tags supports.</summary>
    internal static SchemaSupport Of(IEnumerable<(IReadOnlyList<Type> Components, IReadOnlyList<Type> Tags)> archetypes)
    {
        bool anyLinearVelocity = false, anyInterceptor = false;
        foreach ((IReadOnlyList<Type> components, IReadOnlyList<Type> tags) in archetypes)
        {
            anyLinearVelocity |= components.Contains(typeof(LinearVelocityComponent));
            anyInterceptor |= tags.Contains(typeof(Interceptor));
        }

        return new SchemaSupport(anyLinearVelocity, anyInterceptor);
    }

    /// <summary>What the initialized StarEcs schema supports.</summary>
    internal static SchemaSupport OfSchema() => Of(Ecs.Archetypes.Select(archetype => (Ecs.GetComponents(archetype), Ecs.GetTags(archetype))));
}
