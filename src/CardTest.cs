using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using SpireCoach.Combat;

namespace SpireCoach;

// Tries changes to the deck (a new card, an upgrade, a removal) by playing practice fights in the
// background. Every answer is in HP gained per fight, or null while it's still being worked out.
public static class CardTest
{
    private const int Rounds = 400;
    // How far one HP per practice fight moves a card's score, and the most it can move it.
    public static float Weight = 1.5f;
    private static float Most => Math.Min(45, 11 * Weight);

    private static readonly Dictionary<string, Task<float[]>> Tests = new();
    private static Task<float[]>? _last;

    public static bool Running => _last is { IsCompleted: false };
    public static void Wait(int ms = 15000) => _last?.Wait(ms);

    public static float[]? Adding(Player player, IReadOnlyList<CardModel> offered)
    {
        List<CardModel> sorted = offered.OrderBy(Name, StringComparer.Ordinal).ToList();
        float[]? results = Compare("add", player, sorted.Select(Name), deck => sorted.Select(c => deck.Append(Read(c, player)).ToList()));
        return results == null ? null : offered.Select(c => results[sorted.FindIndex(x => Name(x) == Name(c))]).ToArray();
    }

    // By card name and upgrade level, so copies share one result.
    public static Dictionary<string, float>? Upgrading(Player player)
    {
        List<CardModel> cards = player.Deck.Cards.ToList();
        List<int> tried = Enumerable.Range(0, cards.Count).Where(i => cards[i].IsUpgradable).DistinctBy(i => Name(cards[i])).ToList();
        float[]? results = Compare("upgrade", player, tried.Select(i => Name(cards[i])), deck => tried.Select(i => Replace(deck, i, Read(Upgraded(cards[i]), player))));
        return results == null ? null : tried.Select((i, n) => (Name(cards[i]), results[n])).ToDictionary(x => x.Item1, x => x.Item2);
    }

    public static Dictionary<string, float>? Removing(Player player)
    {
        List<CardModel> cards = player.Deck.Cards.ToList();
        List<int> tried = Enumerable.Range(0, cards.Count).Where(i => cards[i].IsRemovable).DistinctBy(i => Name(cards[i])).ToList();
        float[]? results = Compare("remove", player, tried.Select(i => Name(cards[i])), deck => tried.Select(i => Replace(deck, i, null)));
        return results == null ? null : tried.Select((i, n) => (Name(cards[i]), results[n])).ToDictionary(x => x.Item1, x => x.Item2);
    }

    public static string Name(CardModel c) => c.Id.Entry + "+" + c.CurrentUpgradeLevel;

    public static float Change(float gain) => Math.Clamp(gain * Weight, -Most, Most);

    // Test fights look one turn ahead, so they miss most of what a Power pays back over a long fight: across the
    // bots' runs, Powers passed over with "does little in test fights" were taken by strong players about half the time.
    public static float Change(float gain, CardModel card)
    {
        float change = Change(gain);
        return card.Type == CardType.Power && change < 0 && Deck.MorePowers ? change * 0.4f : change;
    }

    public static CardScore Adjust(CardScore s, float gain)
    {
        float change = Change(gain, s.Card);
        string note = Math.Abs(change) < 4 ? "" : change > 0 ? "does well in test fights, " : "does little in test fights, ";
        return s with { Score = Math.Clamp(s.Score + change, 1, 99), Reason = note + s.Reason };
    }

    // Before the act's boss: how much better upgrading this card is than resting, in HP. Losing counts as 250 or more.
    public static float? SmithOverRest(Player player, CardModel card, int heal)
    {
        if (Weight <= 0)
        {
            return null;
        }
        string key = $"rest|{player.Creature.CurrentHp}|{heal}|{Name(card)}|{DeckKey(player)}";
        float[]? results = Run(key, () =>
        {
            Snapshot tired = Describe(player), rested = Describe(player);
            tired.Hp = player.Creature.CurrentHp;
            rested.Hp = Math.Min(player.Creature.MaxHp, tired.Hp + heal);
            List<CardModel> cards = player.Deck.Cards.ToList();
            List<Playable> deck = cards.Select(c => Read(c, player)).ToList();
            List<Playable> better = Replace(deck, cards.IndexOf(card), Read(Upgraded(card), player));
            return () => Planner.Compare(new() { (rested, deck), (tired, better) }, Rounds, 0, 0, 1);
        });
        return results == null ? null : results[1] - results[0];
    }

    // Chance to beat the act's boss in practice fights with the current deck and HP (no potions).
    public static float? BossOdds(Player player)
    {
        float[]? results = Run($"boss|{player.Creature.CurrentHp}|{DeckKey(player)}", () =>
        {
            Snapshot me = Describe(player);
            me.Hp = player.Creature.CurrentHp;
            List<Playable> deck = player.Deck.Cards.Select(c => Read(c, player)).ToList();
            return () => new[] { Planner.BossOdds(me, deck, Rounds) };
        });
        return results == null ? null : Calibrated(results[0]);
    }

    // Practice fights are played worse than real ones: across 444 real boss fights at Ascension 10, decks won
    // more often than practice said, about the same for every character (a shift of 0.95 in log-odds).
    private static float Calibrated(float odds)
    {
        float p = Math.Clamp(odds, 0.03f, 0.97f);
        return 1f / (1f + MathF.Exp(-(MathF.Log(p / (1 - p)) + 0.95f)));
    }

    // Share of max HP that hallway and elite fights cost the current deck.
    public static float[]? Dangers(Player player) => Weight <= 0 ? null : Run("danger|" + DeckKey(player), () =>
    {
        Snapshot me = Describe(player);
        List<Playable> deck = player.Deck.Cards.Select(c => Read(c, player)).ToList();
        float scale = DangerScale(player.Character.Id.Entry);
        return () => Planner.Dangers(me, deck, Rounds).Select(d => Math.Min(1f, d * scale)).ToArray();
    });

    // Practice elites misjudge some characters more than others (833 real elite fights
    // at Ascension 10, same in older and newer runs): Ironclad loses less than practice says, Silent more.
    private static float DangerScale(string character) => character switch { "IRONCLAD" => 0.8f, "SILENT" => 1.15f, _ => 1f };

    private static string DeckKey(Player player) => $"{player.RunState.CurrentActIndex}|{player.Relics.Count()}|{string.Join(',', player.Deck.Cards.Select(Name))}";

    private static float[]? Compare(string what, Player player, IEnumerable<string> names, Func<List<Playable>, IEnumerable<List<Playable>>> variants)
    {
        if (Weight <= 0)
        {
            return null;
        }
        return Run($"{what}|{DeckKey(player)}|{string.Join(',', names)}", () =>
        {
            Snapshot me = Describe(player);
            List<Playable> deck = player.Deck.Cards.Select(c => Read(c, player)).ToList();
            List<List<Playable>> decks = new() { deck };
            decks.AddRange(variants(deck));
            return () =>
            {
                float[] results = Planner.CompareDecks(me, decks, Rounds);
                return results.Skip(1).Select(r => r - results[0]).ToArray();
            };
        });
    }

    // Reads what it needs from the game right away, then works in the background.
    private static float[]? Run(string key, Func<Func<float[]>> prepare)
    {
        if (!Tests.TryGetValue(key, out Task<float[]>? test))
        {
            if (Running)
            {
                return null; // one at a time
            }
            if (Tests.Count > 30)
            {
                Tests.Clear();
            }
            _last = Tests[key] = test = Task.Run(prepare());
        }
        return test.IsCompletedSuccessfully ? test.Result : null;
    }

    private static List<Playable> Replace(List<Playable> deck, int index, Playable? with)
    {
        List<Playable> copy = new(deck);
        if (with == null)
        {
            copy.RemoveAt(index);
        }
        else
        {
            with.Number = deck[index].Number; // same place in every shuffle
            copy[index] = with;
        }
        return copy;
    }

    private static CardModel Upgraded(CardModel card)
    {
        CardModel copy = card.CanonicalInstance.ToMutable();
        copy.Owner = card.Owner;
        for (int i = 0; i <= card.CurrentUpgradeLevel; i++)
        {
            copy.UpgradeInternal(silent: true);
        }
        return copy;
    }

    // You and your deck as the practice fights see them.
    public static (Snapshot Me, List<Playable> Deck) Practice(Player player)
    {
        Snapshot me = Describe(player);
        me.Hp = player.Creature.CurrentHp;
        return (me, player.Deck.Cards.Select(c => Read(c, player)).ToList());
    }

    private static Playable Read(CardModel card, Player player) =>
        SnapshotBuilder.ReadDeckCard(card, player) ?? new Playable { Name = card.Title, Id = card.GetType().Name, Key = "unplayable", Cost = 99, Kind = CardKind.Other };

    private static Snapshot Describe(Player player)
    {
        string character = player.Character.Id.Entry;
        Snapshot s = new()
        {
            Hp = (int)(player.Creature.MaxHp * 0.8f), MaxHp = player.Creature.MaxHp, Energy = player.MaxEnergy, MaxEnergy = player.MaxEnergy,
            Act = player.RunState.CurrentActIndex + 1, Zone = player.RunState.Act.Id.Entry, NextBoss = player.RunState.Act.BossEncounter.Id.Entry, SecondBoss = player.RunState.Act.SecondBossEncounter?.Id.Entry ?? "",
            Stars = character == "REGENT" ? 3 : 0, OrbSlots = character == "DEFECT" ? 3 : 0,
            Dread = MegaCrit.Sts2.Core.Runs.RunManager.Instance.IsDread()
        };
        // The act's Dominion belongs to its last boss.
        s.Dominion = s.Dread ? (s.SecondBoss != "" ? s.SecondBoss : s.NextBoss) : "";
        foreach (RelicModel relic in player.Relics)
        {
            Apply(relic, player, s);
        }
        Relics.Read(player, s, fighting: false);
        // The first turn, which the planner starts in.
        s.OstyHp = s.Charms.FirstSummon;
        s.Block += s.Charms.Block;
        s.NextDraw += s.Charms.Draw;
        s.StrengthBonus += s.Charms.Strength;
        return s;
    }

    // The relics that plainly change every fight.
    private static void Apply(RelicModel relic, Player player, Snapshot s)
    {
        switch (relic.GetType().Name)
        {
            case "Anchor": s.Block += 10; break;
            case "DiamondDiadem": s.Block += 20; break;
            case "Vajra": s.StrengthBonus += 1; break;
            case "SwordOfJade": s.StrengthBonus += 3; break;
            case "OddlySmoothStone": s.DexterityBonus += 1; break;
            case "Akabeko": s.VigorBonus += 8; break;
            case "Gorget": s.EndTurnBlock += 4; break;
            case "Lantern": s.Energy += 1; break;
            case "VeryHotCocoa": s.Energy += 4; break;
            case "BagOfPreparation": case "RingOfTheSnake": s.NextDraw += 2; break;
            case "BigMushroom": s.NextDraw -= 2; break;
            case "Toolbox": case "ChoicesParadox": case "JeweledMask": s.NextDraw += 1; break;
            case "FakeAnchor": s.Block += 4; break;
            case "BloodVial": s.Hp = Math.Min(s.MaxHp, s.Hp + 2); break;
            case "CrackedCore": s.Orbs.Add(new Orb { Type = "LightningOrb", Passive = 3, Evoke = 8 }); break;
            case "InfusedCore": s.Orbs.AddRange(Enumerable.Range(0, 3).Select(_ => new Orb { Type = "LightningOrb", Passive = 4, Evoke = 9 })); break;
            case "SymbioticVirus": s.Orbs.Add(new Orb { Type = "DarkOrb", Passive = 6, Evoke = 6 }); break;
            case "RunicCapacitor": s.OrbSlots += 3; break;
            case "BagOfMarbles": s.StartVulnerable += 1; break;
            case "RedMask": s.StartWeak += 1; break;
            case "FestivePopper": s.StartDamage += 9; break;
            // One more energy every turn.
            case "BlessedAntler": case "BloodSoakedRose": case "Ectoplasm": case "PhilosophersStone": case "PrismaticGem": case "Sozu":
            case "SpikedGauntlets": case "VelvetChoker": case "WhisperingEarring": case "SealOfGold": case "Bread": case "PaelsFlesh":
                s.MaxEnergy += 1;
                s.Energy += 1;
                break;
        }
    }
}
