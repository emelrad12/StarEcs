using JetBrains.Annotations;

namespace StarEcs;

/// <summary>
/// A part of the program that holds what it works with. The program has one of each: a <see cref="ManagerBag"/> makes every concrete class that derives from this, after the managers that
/// its constructor takes.
/// </summary>
[UsedImplicitly(ImplicitUseKindFlags.InstantiatedWithFixedConstructorSignature, ImplicitUseTargetFlags.WithInheritors)]
public abstract class Manager;

/// <summary>
/// A manager that only the host can make, because it holds what exists before StarEcs starts. It needs no constructor that takes managers, and making the managers without it throws.
/// </summary>
public abstract class HostManager : Manager;
