using System.Text.RegularExpressions;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;

namespace SpireCoach;

// A short text stuck to something on screen (a card, a map node, a button).
public sealed record Badge(Control Anchor, string Text, Color Color, Vector2 Offset);

// What the panel should say right now.
public sealed class Advice
{
    public string Title = "";
    public List<string> Lines = new();
    public List<Badge> Badges = new();

    public void Say(string line) => Lines.Add(line);
}

// Advice for everything outside of playing cards.
public static class Advisors
{
    public static readonly Color Best = new("7CFC7C");
    public static readonly Color Fine = new("F2E6B8");
    public static readonly Color Bad = new("FF8A7A");

    private static readonly Vector2 AboveCard = new(0, -235);

    public static string Escape(string text) => text.Replace("[", "[lb]");
    private static string Good(string text) => $"[color=#7cfc7c]{Escape(text)}[/color]";
    private static string Warn(string text) => $"[color=#ff8a7a]{Escape(text)}[/color]";
    private static string Dim(string text) => $"[color=#b9b3a4]{Escape(text)}[/color]";
    private static string Strip(string text) => Regex.Replace(text, @"\[[^\]]*\]", "");

    private static float HpShare(Player p) => (float)p.Creature.CurrentHp / Math.Max(1, p.Creature.MaxHp);

    public static IEnumerable<T> FindAll<T>(Node root) where T : Node
    {
        foreach (Node child in root.GetChildren())
        {
            if (child is T match)
            {
                yield return match;
            }
            foreach (T nested in FindAll<T>(child))
            {
                yield return nested;
            }
        }
    }

    // ---- Picking one of several cards -------------------------------------------------------

    public static Advice CardReward(Control screen, Player player, bool canSkip)
    {
        Deck deck = new(player);
        Advice a = new() { Title = "Card reward" };
        List<(NCardHolder Holder, CardScore Score)> cards = FindAll<NCardHolder>(screen)
            .Where(h => h.CardModel != null && h.IsVisibleInTree())
            .Select(h => (h, deck.Score(h.CardModel!)))
            .OrderByDescending(c => c.Item2.Score).ToList();
        if (cards.Count == 0)
        {
            return a;
        }
        float[]? gains = CardTest.Adding(player, cards.Select(c => c.Score.Card).ToList());
        if (gains != null)
        {
            cards = cards.Select((c, i) => (c.Holder, CardTest.Adjust(c.Score, gains[i]))).OrderByDescending(c => c.Item2.Score).ToList();
        }
        else
        {
            a.Title = "Card reward (testing cards...)";
        }
        float bar = deck.SkipLine;
        bool skip = canSkip && cards[0].Score.Score < bar;
        a.Say(skip
            ? $"{Good("Skip")} - nothing here improves your deck."
            : $"Take {Good(cards[0].Score.Card.Title)}");
        foreach ((NCardHolder holder, CardScore s) in cards)
        {
            bool best = !skip && s == cards[0].Score;
            a.Say($"[b]{s.Grade}[/b] {Escape(s.Card.Title)} {Dim($"{s.Score:0} - {s.Reason}")}");
            a.Badges.Add(new Badge(holder, best ? $"{s.Grade}  PICK" : s.Grade, best ? Best : s.Score < bar ? Bad : Fine, AboveCard));
        }
        string needs = deck.Needs();
        if (needs.Length > 0)
        {
            a.Say(Dim($"Deck ({deck.Size} cards) still needs: {needs}"));
        }
        return a;
    }

    // ---- Choosing cards from the deck: upgrade, remove, transform ------------------------------

    public static Advice? DeckSelection(NCardGridSelectionScreen screen, Player player)
    {
        string prompt = Traverse.Create(screen).Field("_prefs").GetValue() is CardSelectorPrefs prefs ? prefs.Prompt.LocEntryKey : "";
        prompt = screen is NDeckUpgradeSelectScreen ? "TO_UPGRADE" : screen is NDeckTransformSelectScreen ? "TO_TRANSFORM" : prompt;
        IEnumerable<CardModel> choices = Traverse.Create(screen).Field("_cards").GetValue() as IReadOnlyList<CardModel> ?? [];
        List<CardModel> ranked = CardChoice.Rank(prompt, choices, player);
        if (ranked.Count == 0)
        {
            return null;
        }
        Advice a = new() { Title = CardChoice.Verb(prompt) };
        a.Say($"Choose {Good(ranked[0].Title)}");
        List<string> next = ranked.Select(r => r.Title).Distinct().Skip(1).Take(3).ToList();
        if (next.Count > 0)
        {
            a.Say(Dim("Then: " + string.Join(", ", next)));
        }
        NCardHolder? holder = FindAll<NCardHolder>(screen).FirstOrDefault(h => h.CardModel == ranked[0] && h.IsVisibleInTree());
        if (holder != null)
        {
            a.Badges.Add(new Badge(holder, "BEST", Best, AboveCard));
        }
        return a;
    }

    // ---- Relics --------------------------------------------------------------------------------

    private static readonly Dictionary<string, float> RelicScores = Knowledge.LoadRelics();

    public static float RelicScore(RelicModel relic, Player player)
    {
        if (Knowledge.RelicPickRate(player.Character.Id.Entry, relic.Id.Entry) is { } taken)
        {
            return 40 + 50 * taken;
        }
        float score = RelicScores.GetValueOrDefault(relic.GetType().Name, relic.Rarity switch
        {
            RelicRarity.Rare => 62, RelicRarity.Ancient => 64, RelicRarity.Uncommon => 57, RelicRarity.Shop => 56, RelicRarity.Event => 52, _ => 53
        });
        // Max HP and healing are worth more when you're low.
        if (relic.GetType().Name is "Pear" or "Mango" or "Strawberry" or "LeesWaffle" or "MeatOnTheBone" or "BloodVial" && HpShare(player) < 0.5f)
        {
            score += 7;
        }
        return score;
    }

    public static Advice? Relics(Node screen, Player player)
    {
        List<(Control Holder, RelicModel Relic, float Score)> relics = new();
        foreach (NRelic node in FindAll<NRelic>(screen).Where(r => r.IsVisibleInTree()))
        {
            if (node.Model != null && relics.All(r => r.Relic != node.Model))
            {
                relics.Add((node, node.Model, RelicScore(node.Model, player)));
            }
        }
        if (relics.Count < 2)
        {
            return null;
        }
        relics = relics.OrderByDescending(r => r.Score).ToList();
        Advice a = new() { Title = "Choose a relic" };
        a.Say($"Take {Good(relics[0].Relic.Title.GetFormattedText())}");
        foreach ((Control _, RelicModel relic, float score) in relics)
        {
            a.Say($"[b]{Deck.Grade(score)}[/b] {Escape(relic.Title.GetFormattedText())}");
        }
        a.Badges.Add(new Badge(relics[0].Holder, "BEST", Best, new Vector2(0, -60)));
        return a;
    }

    // ---- Shop ----------------------------------------------------------------------------------

    public static Advice Shop(NMerchantInventory shop, Player player)
    {
        Deck deck = new(player);
        Advice a = new() { Title = "Shop" };
        List<(MerchantEntry Entry, string Name, float Score, string Why)> offers = new();
        MerchantInventory? stock = shop.Inventory;
        if (stock == null)
        {
            return a;
        }
        foreach (MerchantEntry entry in stock.AllEntries.Where(e => e.IsStocked))
        {
            switch (entry)
            {
                case MerchantCardEntry { CreationResult.Card: { } card } c:
                    CardScore s = deck.Score(card);
                    offers.Add((entry, card.Title, s.Score + (c.IsOnSale ? 6 : 0), s.Reason));
                    break;
                case MerchantRelicEntry { Model: { } relic }:
                    offers.Add((entry, relic.Title.GetFormattedText(), RelicScore(relic, player) + 6, "relic"));
                    break;
                case MerchantPotionEntry { Model: { } potion } when player.HasOpenPotionSlots:
                    offers.Add((entry, potion.Title.GetFormattedText(), 50 + (HpShare(player) < 0.5f ? 8 : 0), "potion"));
                    break;
                case MerchantCardRemovalEntry:
                    CardModel? worst = CardChoice.Rank("TO_REMOVE", deck.Cards, player).FirstOrDefault();
                    if (worst != null)
                    {
                        offers.Add((entry, $"Remove {worst.Title}", Math.Min(88, deck.RemovalValue(worst) - 5), "thinner deck"));
                    }
                    break;
            }
        }
        // Cards and removal: let the practice fights have a say.
        List<CardModel> cards = stock.AllEntries.OfType<MerchantCardEntry>().Where(e => e.IsStocked && e.CreationResult?.Card != null).Select(e => e.CreationResult!.Card).ToList();
        if (CardTest.Adding(player, cards) is { } gains)
        {
            offers = offers.Select(o => o.Entry is MerchantCardEntry { CreationResult.Card: { } card }
                ? (o.Entry, o.Name, Math.Clamp(o.Score + CardTest.Change(gains[cards.IndexOf(card)]), 1, 99), o.Why) : o).ToList();
        }
        if (player.Potions.FirstOrDefault(p => p.GetType().Name == "FoulPotion") is { } foul)
        {
            a.Say($"Close the shop and throw {Good(foul.Title.GetFormattedText())} at the merchant: +{foul.DynamicVars.Gold.IntValue} gold");
        }
        // Strongest first, as long as the gold lasts. Cheaper things need a little less to be worth it.
        int gold = player.Gold;
        List<(MerchantEntry Entry, string Name, float Score, string Why)> buy = new();
        foreach (var offer in offers.OrderByDescending(o => o.Score - o.Entry.Cost * 0.04f))
        {
            if (offer.Entry.Cost <= gold && offer.Score >= 60)
            {
                buy.Add(offer);
                gold -= offer.Entry.Cost;
            }
        }
        if (buy.Count == 0)
        {
            a.Say($"{Good("Save your gold")} - nothing you can afford is worth it.");
        }
        for (int i = 0; i < buy.Count; i++)
        {
            a.Say($"{i + 1}. {Good(buy[i].Name)} {Dim($"{buy[i].Entry.Cost}g - {buy[i].Why}")}");
            NMerchantSlot? slot = shop.GetAllSlots().FirstOrDefault(s => s.Entry == buy[i].Entry);
            if (slot != null)
            {
                a.Badges.Add(new Badge(slot, $"BUY {i + 1}", Best, new Vector2(0, -60)));
            }
        }
        var tooExpensive = offers.Where(o => o.Entry.Cost > player.Gold && o.Score >= 72).OrderByDescending(o => o.Score).FirstOrDefault();
        if (tooExpensive.Entry != null)
        {
            a.Say(Dim($"Out of reach: {tooExpensive.Name} ({tooExpensive.Entry.Cost}g)"));
        }
        return a;
    }

    // ---- Rest site -----------------------------------------------------------------------------

    public static Advice? RestSite(NRestSiteRoom room, Player player)
    {
        List<RestSiteOption> options = room.Options.Where(o => o.IsEnabled).ToList();
        if (options.Count == 0)
        {
            return null;
        }
        Deck deck = new(player);
        float hp = HpShare(player);
        MapPoint? here = player.RunState.CurrentMapPoint;
        bool bossNext = here?.Children.Any(c => c.PointType == MapPointType.Boss) ?? false;
        bool eliteNext = here != null && here.Children.Count > 0 && here.Children.All(c => c.PointType == MapPointType.Elite);
        int heal = (int)HealRestSiteOption.GetHealAmount(player);
        int missing = player.Creature.MaxHp - player.Creature.CurrentHp;
        CardModel? smith = CardChoice.Rank("TO_UPGRADE", deck.Cards.Where(c => c.IsUpgradable), player).FirstOrDefault();
        float? smithGain = bossNext && smith != null && missing > 0 ? CardTest.SmithOverRest(player, smith, Math.Min(heal, missing)) : null;
        float comfortable = bossNext ? 0.8f : eliteNext ? 0.65f : 0.5f;

        (RestSiteOption Option, float Score, string Why) Rate(RestSiteOption o)
        {
            switch (o.OptionId)
            {
                case "HEAL":
                    if (bossNext && hp < 0.6f)
                    {
                        return (o, 85, $"you're at {hp:P0} HP with the boss next, heals {Math.Min(heal, missing)}");
                    }
                    if (smithGain is { } worse)
                    {
                        return (o, worse < 0 ? 80 : 30, worse < 0 ? $"practice fights against the boss go better, heals {Math.Min(heal, missing)}" : $"practice fights against the boss go better with the upgrade, heals {Math.Min(heal, missing)}");
                    }
                    // Plan the rest of the act both ways.
                    if (!bossNext && here != null && here.Children.Count > 0 && smith != null)
                    {
                        float healed = hp + heal / (float)player.Creature.MaxHp;
                        float gain = Outlook(here, healed, deck, player) - Outlook(here, hp, deck, player) - UpgradeWorth;
                        return (o, gain > 0 ? 80 : 30, gain > 0 ? $"you'll need the HP on the way to the boss, heals {Math.Min(heal, missing)}" : $"you have enough HP for the way ahead, heals {Math.Min(heal, missing)}");
                    }
                    float need = hp < comfortable ? 75 + (comfortable - hp) * 60 : 30;
                    string why = hp < comfortable
                        ? $"you're at {hp:P0} HP{(bossNext ? " with the boss next" : eliteNext ? " with an elite next" : "")}"
                        : "you have enough HP";
                    return (o, Math.Min(heal, missing) < heal / 2 ? 10 : need, $"{why}, heals {Math.Min(heal, missing)}");
                case "SMITH":
                    return smith == null ? (o, 5, "nothing to upgrade") : (o, 50 + Math.Min(18, deck.UpgradeValue(smith)), $"upgrade {smith.Title}");
                case "DIG":
                    return (o, 64, "a free relic");
                case "LIFT":
                    return (o, bossNext && hp < 0.8f ? 55 : 63, "permanent Strength");
                case "MEND":
                    return (o, hp < 0.5f ? 20 : 45, "if a teammate is low");
                default:
                    return (o, 58, "special option");
            }
        }

        List<(RestSiteOption Option, float Score, string Why)> ranked = options.Select(Rate).OrderByDescending(r => r.Score).ToList();
        Advice a = new() { Title = "Rest site" };
        a.Say($"{Good(ranked[0].Option.Title.GetFormattedText())} - {Escape(ranked[0].Why)}");
        foreach ((RestSiteOption option, float _, string why) in ranked.Skip(1))
        {
            a.Say(Dim($"{option.Title.GetFormattedText()}: {why}"));
        }
        NRestSiteButton? button = room.GetButtonForOption(ranked[0].Option);
        if (button != null)
        {
            a.Badges.Add(new Badge(button, "BEST", Best, new Vector2(0, -90)));
        }
        return a;
    }

    // ---- Map -----------------------------------------------------------------------------------

    // In fortieths of your max HP.
    private static int _hallwayCost, _eliteCost;
    private const int Full = 40;

    private sealed record Route(float Score, List<MapPoint> Points);

    public static Advice? Map(NMapScreen map, Player player)
    {
        MapPoint? here = player.RunState.CurrentMapPoint;
        IEnumerable<MapPoint> next = here != null ? here.Children : player.RunState.Map.startMapPoints;
        List<MapPoint> choices = next.OrderBy(p => p.coord.col).ToList();
        if (choices.Count == 0 || choices[0].PointType == MapPointType.Boss)
        {
            return null;
        }
        Deck deck = new(player);
        float eliteCost = EstimateCosts(player, deck);
        Dictionary<(MapPoint, int, int), Route> memo = new();
        int hp = (int)(HpShare(player) * Full);
        List<(MapPoint Point, Route Route)> routes = choices
            .Select(c => (c, BestRoute(c, hp, Math.Min(player.Gold / 50, 10), deck, player, memo)))
            .OrderByDescending(r => r.Item2.Score).ToList();

        Advice a = new() { Title = "Path" };
        (MapPoint best, Route route) = routes[0];
        a.Say($"Go to {Good(Name(best.PointType))}{(choices.Count > 1 ? Escape(" " + Position(best, choices)) : "")}");
        a.Say("Route: " + string.Join(" > ", route.Points.Take(7).Select(p => Escape(Name(p.PointType)))) + (route.Points.Count > 7 ? " ..." : ""));
        a.Say(Dim($"{route.Points.Count(p => p.PointType == MapPointType.Elite)} elites, {route.Points.Count(p => p.PointType == MapPointType.RestSite)} rests, "
            + $"{route.Points.Count(p => p.PointType == MapPointType.Shop)} shops before the boss"));
        if (CardTest.BossOdds(player) is { } odds)
        {
            string boss = player.RunState.Act.BossEncounter.Title.GetFormattedText();
            a.Say(Dim($"Practice fights against {boss}: your deck wins {odds:P0} right now"));
        }
        if (HpShare(player) < 0.45f)
        {
            a.Say(Warn("Low HP: avoid elites until you rest."));
        }
        else if (eliteCost < 0.25f)
        {
            a.Say(Dim("Your deck looks ready for elites."));
        }
        string needs = deck.Needs();
        if (needs.Length > 0)
        {
            a.Say(Dim($"Still needs: {needs}"));
        }
        int step = 1;
        Dictionary<MapPoint, NMapPoint> nodes = FindAll<NMapPoint>(map).Where(n => n.Point != null).DistinctBy(n => n.Point).ToDictionary(n => n.Point);
        foreach (MapPoint p in route.Points.Where(p => p.PointType != MapPointType.Boss))
        {
            // The map scrolls under the top bar; don't draw badges over it.
            if (nodes.TryGetValue(p, out NMapPoint? node) && node.GlobalPosition.Y > 110)
            {
                a.Badges.Add(new Badge(node, step == 1 ? "GO" : step.ToString(), step == 1 ? Best : Fine, new Vector2(0, -34)));
            }
            step++;
        }
        return a;
    }

    private static string Position(MapPoint p, List<MapPoint> choices)
    {
        int i = choices.IndexOf(p);
        return i == 0 ? "(left)" : i == choices.Count - 1 ? "(right)" : "(middle)";
    }

    private static string Name(MapPointType type) => type switch
    {
        MapPointType.RestSite => "Rest", MapPointType.Unknown => "Unknown (?)", MapPointType.Monster => "Fight", _ => type.ToString()
    };

    // What fights cost, as a share of max HP. Practice fights are played worse than real ones, so their
    // result is only used to tell strong and weak decks apart around what those fights cost in real runs.
    private static float EstimateCosts(Player player, Deck deck)
    {
        float[]? dangers = CardTest.Dangers(player);
        (float hallway, float elite, float usual) = deck.Act switch { 1 => (0.05f, 0.26f, 0.65f), 2 => (0.1f, 0.48f, 0.74f), _ => (0.12f, 0.4f, 0.92f) };
        if (dangers != null)
        {
            elite *= Math.Clamp(dangers[1] / usual, 0.4f, 1.4f);
            hallway *= Math.Clamp(dangers[1] / usual, 0.5f, 1.5f);
        }
        _hallwayCost = (int)MathF.Round(hallway * Full);
        _eliteCost = (int)MathF.Round(elite * Full);
        return elite;
    }

    // The same route planning, for choosing between resting and something else: how good the rest of the act looks.
    private static float Outlook(MapPoint here, float hpShare, Deck deck, Player player)
    {
        EstimateCosts(player, deck);
        Dictionary<(MapPoint, int, int), Route> memo = new();
        return here.Children.Max(c => BestRoute(c, (int)(Math.Min(1f, hpShare) * Full), Math.Min(player.Gold / 50, 10), deck, player, memo).Score);
    }

    // Best way to the boss from this node. HP is tracked in fortieths and gold in steps of 50, so routes can be reused.
    private static Route BestRoute(MapPoint p, int hp, int gold, Deck deck, Player player, Dictionary<(MapPoint, int, int), Route> memo)
    {
        if (memo.TryGetValue((p, hp, gold), out Route? known))
        {
            return known;
        }
        float score = 0;
        int hpAfter = hp;
        int goldAfter = gold;
        switch (p.PointType)
        {
            case MapPointType.Monster:
                score = deck.Act == 1 && p.coord.row <= 4 ? 4.5f : 2.5f;
                hpAfter -= _hallwayCost;
                break;
            case MapPointType.Elite:
                score = 14; // relics win runs; what it costs is counted below
                hpAfter -= _eliteCost;
                goldAfter += 1;
                break;
            case MapPointType.RestSite:
                return memo[(p, hp, gold)] = BestRest(p, hp, gold, deck, player, memo);
            case MapPointType.Boss:
                score = hp * 0.6f; // healthier at the boss wins more often
                break;
            case MapPointType.Shop:
                score = gold >= 4 ? 7 : gold >= 2 ? 4 : 1;
                goldAfter = Math.Max(0, gold - 4);
                break;
            case MapPointType.Treasure:
                score = 6;
                break;
            case MapPointType.Unknown:
                score = 3.5f;
                hpAfter -= _hallwayCost / 2;
                break;
        }
        // Walking around nearly dead is what loses runs.
        if (hpAfter < hp)
        {
            // Fights vary a lot: this is the chance that it costs far more than usual.
            score -= 60f / (1f + MathF.Exp(hpAfter / (p.PointType == MapPointType.Elite ? 4.5f : 2.5f)));
        }
        hpAfter = Math.Clamp(hpAfter, 1, Full);
        goldAfter = Math.Clamp(goldAfter, 0, 10);
        Route? best = p.Children.Select(c => BestRoute(c, hpAfter, goldAfter, deck, player, memo)).MaxBy(r => r.Score);
        List<MapPoint> points = new() { p };
        if (best != null)
        {
            points.AddRange(best.Points);
        }
        return memo[(p, hp, gold)] = new Route(score + (best?.Score ?? 0), points);
    }

    // Heal or upgrade, whichever leaves the rest of the route better.
    private static Route BestRest(MapPoint p, int hp, int gold, Deck deck, Player player, Dictionary<(MapPoint, int, int), Route> memo)
    {
        Route? Next(int health) => p.Children.Select(c => BestRoute(c, health, gold, deck, player, memo)).MaxBy(r => r.Score);
        Route? healed = Next(Math.Min(Full, hp + Full * 3 / 10)), upgraded = Next(hp);
        float heal = healed?.Score ?? 0, upgrade = UpgradeWorth + (upgraded?.Score ?? 0);
        List<MapPoint> points = new() { p };
        points.AddRange((heal > upgrade ? healed : upgraded)?.Points ?? new());
        return new Route(1 + Math.Max(heal, upgrade), points);
    }

    private const float UpgradeWorth = 6f;

    // ---- Events --------------------------------------------------------------------------------

    public static Advice? Event(NEventRoom room, Player player)
    {
        List<NEventOptionButton> buttons = FindAll<NEventOptionButton>(room).Where(b => b.IsVisibleInTree() && b.Option is { IsLocked: false }).ToList();
        if (buttons.Count < 2 || buttons.All(b => b.Option.IsProceed))
        {
            return null;
        }
        var ranked = buttons.Select(b => (Button: b, Rated: RateOption(b.Option, player))).OrderByDescending(r => r.Rated.Score).ToList();
        Advice a = new() { Title = "Event" };
        a.Say($"Choose {Good(Strip(ranked[0].Button.Option.Title.GetFormattedText()))}{(ranked[0].Rated.Why.Length > 0 ? Escape(" - " + ranked[0].Rated.Why) : "")}");
        foreach (var r in ranked.Where(r => r.Rated.Kills))
        {
            a.Say(Warn($"{Strip(r.Button.Option.Title.GetFormattedText())} would kill you!"));
        }
        a.Say(Dim("Events are rough guesses: read the options too."));
        a.Badges.Add(new Badge(ranked[0].Button, "BEST?", Best, new Vector2(0, -8)));
        return a;
    }

    private static (float Score, string Why, bool Kills) RateOption(EventOption option, Player player)
    {
        if (option.WillKillPlayer?.Invoke(player) ?? false)
        {
            return (-1000, "", true);
        }
        float score = 0;
        List<(float Weight, string Text)> why = new();
        void Add(float amount, string text)
        {
            score += amount;
            why.Add((amount, text));
        }
        if (option.Relic != null)
        {
            Add((RelicScore(option.Relic, player) - 40) * 0.7f, "good relic");
            if (option.Relic.Rarity == RelicRarity.Ancient)
            {
                return (score, "a strong relic", false); // the text only describes the relic, which is rated already
            }
        }
        // The options only exist as text, so read the English wording.
        string text = Strip(option.Description.GetFormattedText()).ToLowerInvariant();
        float hpPrice = 0.5f + 1.2f * (1 - HpShare(player));
        foreach (Match m in Regex.Matches(text, @"(lose|take|gain|heal)\s+(\d+)\s+(max hp|hp|damage|gold)"))
        {
            float n = float.Parse(m.Groups[2].Value);
            bool gain = m.Groups[1].Value is "gain" or "heal";
            switch (m.Groups[3].Value)
            {
                case "max hp": Add(gain ? n * 1.3f : -n * 1.5f, gain ? "Max HP" : "costs Max HP"); break;
                case "gold": Add((gain ? 1 : -1) * n * 0.08f, gain ? "gold" : "costs gold"); break;
                default:
                    if (!gain && n >= player.Creature.CurrentHp)
                    {
                        return (-1000, "", true);
                    }
                    Add((gain ? Math.Min(n, player.Creature.MaxHp - player.Creature.CurrentHp) : -n) * hpPrice, gain ? "healing" : "costs HP");
                    break;
            }
        }
        void Word(string pattern, float amount, string label)
        {
            if (Regex.IsMatch(text, pattern))
            {
                Add(amount, label);
            }
        }
        Word(@"remove .*card", 9, "removes a card");
        Word(@"upgrade", 8, "upgrades");
        Word(@"transform", 6, "transforms a card");
        Word(@"enchant", 7, "enchants a card");
        Word(@"potion", 4, "potion");
        Word(@"curse|add .*(regret|doubt|decay|injury|clumsy|shame|writhe|normality|guilty)", -12, "adds a curse");
        if (option.Relic == null)
        {
            Word(@"relic", 13, "relic");
        }
        Word(@"rare card", 6, "rare card");
        string reason = string.Join(", ", why.Where(w => w.Weight > 0).OrderByDescending(w => w.Weight).Take(2).Select(w => w.Text));
        return (score, reason, false);
    }
}
