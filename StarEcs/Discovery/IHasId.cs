namespace StarEcs;

/// <summary>A type that <see cref="TypeHelper.InstantiateAllTypesAndGiveIds{T}"/> numbers by its position in the instantiated list.</summary>
public interface IHasId
{
    int Id { get; set; }
}
