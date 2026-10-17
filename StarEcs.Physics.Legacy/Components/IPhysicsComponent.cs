namespace StarEcs.Physics.Legacy;

/// <summary>
/// Implemented by a game-declared component that stores physics data, so a physics world can read and write it without knowing the component's layout.
/// </summary>
public interface IPhysicsComponent<TSelf, TData> where TSelf : struct, IPhysicsComponent<TSelf, TData> where TData : struct
{
    static abstract ref TData Data(ref TSelf component);
}
