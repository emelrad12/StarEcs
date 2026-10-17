namespace StarEcs.UpdateFixtures;

[IsStage]
public sealed class ModStage;

public sealed class ModMarker;

[IsManager]
public sealed class ModManager
{
    public ModManager(ManagerBag managers) { }

    [UpdatesIn(typeof(ModStage))]
    private void Update(UpdateContext context) => context.Set(new ModMarker());
}
