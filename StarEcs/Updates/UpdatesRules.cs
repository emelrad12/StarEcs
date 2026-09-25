namespace StarEcs;

public sealed class UpdatesRules
{
    public UpdatesRules(params Type[] baseStages)
    {
        ArgumentNullException.ThrowIfNull(baseStages);
        var snapshot = baseStages.ToArray();
        if (snapshot.Any(stage => stage is null)) throw new ArgumentException("Base stages cannot contain null.", nameof(baseStages));
        if (snapshot.Distinct().Count() != snapshot.Length) throw new ArgumentException("Base stages cannot be repeated.", nameof(baseStages));
        BaseStages = Array.AsReadOnly(snapshot);
    }

    public IReadOnlyList<Type> BaseStages { get; }
}
