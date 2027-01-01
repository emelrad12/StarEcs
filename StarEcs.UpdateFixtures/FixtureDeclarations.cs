namespace StarEcs.UpdateFixtures;

[IsStage]
public sealed class ModStage;

public sealed class ModMarker;

[IsManager]
public sealed class ModManager
{
    [UpdatesIn(typeof(ModStage))]
    private void Update(UpdateContext context) => context.Set(new ModMarker());
}
