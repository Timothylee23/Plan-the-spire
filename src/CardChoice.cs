using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;

namespace SpireCoach;

// "Choose a card to ..." - which of the offered cards to pick, for every kind of selection
// in and out of fights. The game says what will happen to the card through the prompt's text key.
public static class CardChoice
{
    private static readonly string[] PutsBack = { "PHOTON_CUT", "GLIMMER", "THINKING_AHEAD" };
    private static readonly string[] GivesUp = { "GUARDS", "PURITY", "GAMBLING_CHIP", "GAMBLERS_BREW" };

    public static string Verb(string prompt) => prompt switch
    {
        "TO_UPGRADE" => "Upgrade a card", "TO_REMOVE" => "Remove a card", "TO_TRANSFORM" => "Transform a card",
        "TO_DISCARD" => "Discard", "TO_EXHAUST" => "Exhaust", "TO_ENCHANT" => "Enchant a card",
        _ => PutsBack.Any(prompt.StartsWith) ? "Put a card back" : "Choose a card"
    };

    // Knowledge Demon makes you pick a curse three times. Disintegration stacks into big damage every
    // turn, so take it at most once: lose a card of draw first, then cap plays at three unless the deck
    // lives on many cheap cards, and give up an energy only once Disintegration is already in play.
    // In Dread its Dominion offers Sloth or Amnesia at the start of other fights.
    private static float CurseWorth(CardModel c, Player player)
    {
        MegaCrit.Sts2.Core.Entities.Creatures.Creature me = player.Creature;
        int burning = me.Powers.Where(p => p.GetType().Name == "DisintegrationPower").Sum(p => p.Amount);
        List<CardModel> deck = player.PlayerCombatState?.AllCards.ToList() ?? player.Deck.Cards.ToList();
        float cheap = deck.Count == 0 ? 0 : deck.Count(d => !d.EnergyCost.CostsX && d.EnergyCost.GetAmountToSpend() == 0 && d.Type is not (CardType.Status or CardType.Curse)) / (float)deck.Count;
        return c.GetType().Name switch
        {
            "Disintegration" => burning > 0 ? 0 : 10,
            "MindRot" => 20,
            "Sloth" => cheap > 0.25f ? 5 : 20,
            "WasteAway" => burning > 0 ? 20 : 5,
            // Only the Knowledge Demon's Dominion in Dread offers it, against Sloth. It costs just the first turn's
            // draw and energy, while Sloth lasts the whole fight; Sloth costs little only to a deck that seldom
            // plays more than 3 cards a turn anyway.
            "Amnesia" => cheap <= 0.1f && player.MaxEnergy <= 3 ? 4 : 25,
            _ => 0
        };
    }

    // Best pick first.
    public static List<CardModel> Rank(string prompt, IEnumerable<CardModel> cards, Player player)
    {
        if (cards.Any() && cards.All(c => c is MegaCrit.Sts2.Core.Models.Monsters.KnowledgeDemon.IChoosable))
        {
            return cards.OrderByDescending(c => CurseWorth(c, player)).ToList();
        }
        Deck deck = new(player);
        int energy = CombatManager.Instance.IsInProgress ? player.PlayerCombatState?.Energy ?? 0 : 99;
        bool Affordable(CardModel c) => !c.EnergyCost.CostsX && c.EnergyCost.GetAmountToSpend() <= energy;
        bool Junk(CardModel c) => c.Type is (CardType.Status or CardType.Curse) && c.GetType().Name != "FranticEscape";
        float Worth(CardModel c) => c.GetType().Name == "FranticEscape" ? 95 : Junk(c) ? -20 : deck.Score(c).Score;

        Dictionary<string, float>? tested = prompt == "TO_UPGRADE" ? CardTest.Upgrading(player) : prompt is "TO_REMOVE" or "TO_TRANSFORM" ? CardTest.Removing(player) : null;
        float Tested(CardModel c) => tested != null && tested.TryGetValue(CardTest.Name(c), out float gain) ? CardTest.Change(gain) : 0;

        float Value(CardModel c)
        {
            if (prompt == "TO_UPGRADE")
            {
                return deck.UpgradeValue(c) * 0.5f + Tested(c);
            }
            if (prompt is "TO_REMOVE" or "TO_TRANSFORM")
            {
                return deck.RemovalValue(c) + Tested(c);
            }
            if (prompt == "TO_DISCARD")
            {
                // Sly cards are played for free when discarded.
                return c.Keywords.Contains(CardKeyword.Sly) ? 200 : -Worth(c) - (Affordable(c) ? 15 : 0);
            }
            if (prompt == "TO_EXHAUST" || GivesUp.Any(prompt.StartsWith))
            {
                return -Worth(c);
            }
            if (prompt.StartsWith("TOUCH_OF_INSANITY"))
            {
                return Junk(c) ? -50 : Worth(c) * 0.3f + c.EnergyCost.GetAmountToSpend() * 25; // free for the rest of the fight
            }
            if (PutsBack.Any(prompt.StartsWith))
            {
                // It comes back next turn, so return something good that can't be played now.
                return Junk(c) ? -50 : Affordable(c) ? -Worth(c) : 100 + Worth(c);
            }
            return Worth(c) + (Affordable(c) ? 10 : 0);
        }

        return cards.Select(c => (Card: c, Value: Value(c))).OrderByDescending(c => c.Value).Select(c => c.Card).ToList();
    }
}
