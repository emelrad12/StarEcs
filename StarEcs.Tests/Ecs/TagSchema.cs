namespace StarEcs.Tests.Ecs;

/// <summary>An archetype with 65 tags, so each slot holds two tag words; <see cref="Wide64"/> is the only tag in the second word.</summary>
[WithComponent(typeof(WidePayload))]
public struct WideTagged : IArchetype;

[Component]
public struct WidePayload
{
    public int Value;
}

/// <summary>A tag of the destructor fixture, so destructors can be shown reading and writing tags.</summary>
[Tag, PartOf(typeof(DestructibleArchetype))]
public struct DestructibleMarked;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide00;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide01;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide02;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide03;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide04;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide05;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide06;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide07;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide08;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide09;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide10;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide11;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide12;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide13;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide14;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide15;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide16;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide17;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide18;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide19;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide20;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide21;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide22;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide23;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide24;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide25;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide26;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide27;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide28;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide29;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide30;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide31;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide32;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide33;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide34;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide35;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide36;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide37;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide38;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide39;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide40;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide41;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide42;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide43;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide44;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide45;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide46;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide47;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide48;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide49;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide50;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide51;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide52;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide53;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide54;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide55;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide56;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide57;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide58;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide59;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide60;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide61;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide62;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide63;

[Tag, PartOf(typeof(WideTagged))]
public struct Wide64;

/// <summary>A tag no archetype declares, so a query filter naming it is shown to throw (entity tags spec C11).</summary>
[Tag]
public struct UnusedTag;

/// <summary>An archetype without any tags that shares <see cref="WidePayload"/> with <see cref="WideTagged"/>, so a filter is shown on an archetype with no bit arrays but alive and zero words.</summary>
[WithComponent(typeof(WidePayload))]
public struct TaglessArchetype : IArchetype;
