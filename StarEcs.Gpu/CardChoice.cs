namespace StarEcs.Gpu;

/// <summary>What decides which graphics card is taken.</summary>
/// <param name="Usable">Whether the card can do what the accelerator needs, above all trace rays.</param>
/// <param name="Separate">Whether it is a card of its own, not one built into the processor.</param>
/// <param name="Memory">The bytes of its own memory.</param>
internal readonly record struct CardFacts(bool Usable, bool Separate, ulong Memory);

internal static class CardChoice
{
    /// <summary>The index of the card to take, or -1: of the usable ones a separate card before one built into the processor, and then the one with the most memory.</summary>
    internal static int Best(ReadOnlySpan<CardFacts> cards)
    {
        int best = -1;
        for (int index = 0; index < cards.Length; index++)
            if (cards[index].Usable && (best < 0 || (cards[index].Separate, cards[index].Memory).CompareTo((cards[best].Separate, cards[best].Memory)) > 0)) best = index;
        return best;
    }
}
