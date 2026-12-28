namespace StarEcs;

/// <summary>
/// States that the entity named here is alive whenever it is read, so its components and tags need no <see cref="IEntity.IsAlive"/> before they are used
/// (SECS029). Put it where the program's own rules keep the handle good, such as on a part's link to the ship it is destroyed with. On what holds several
/// handles, such as an array, a list or a tuple, it covers each of them.
/// <para>
/// A handle parameter and a returned handle promise a living entity without it. The analyzer takes this attribute at its word, and what it states is checked
/// only in a program that turns on the <c>StarEcs.LivenessChecks</c> runtime option, as tests do.
/// </para>
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Parameter | AttributeTargets.ReturnValue)]
public sealed class AliveAttribute : Attribute
{
    /// <summary>Whether the handle may also be none, as in a list with empty places. <see cref="IEntity.IsNone"/> then has to rule that out before each use.</summary>
    public bool OrNone { get; init; }
}

/// <summary>
/// States that a handle parameter or a returned handle may name an entity that is gone, or none. Callers may then pass any handle, and whoever uses it has to ask
/// <see cref="IEntity.IsAlive"/> first. Without it both promise a living entity. A field or property needs no such mark, because it promises nothing.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.ReturnValue)]
public sealed class MaybeDeadAttribute : Attribute;
