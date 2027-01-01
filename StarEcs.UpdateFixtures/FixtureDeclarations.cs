namespace StarEcs.UpdateFixtures;

[IsStage]
public sealed class ModStage;

public sealed class ModMarker;

public sealed class ModManager : Manager
{
    [UpdatesIn(typeof(ModStage))]
    private void Update(UpdateContext context) => context.Set(new ModMarker());
}
