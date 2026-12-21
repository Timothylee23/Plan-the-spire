using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;

namespace SpireCoach;

public sealed record CardScore(CardModel Card, float Score, string Reason)
{
    public string Grade => Deck.Grade(Score);
}

// What the current deck has and lacks, and how much a given card would help it.
public sealed class Deck
{
    private readonly Player _player;
    private readonly List<CardModel> _cards;
    private readonly Dictionary<string, int> _tags = new();
    private readonly Dictionary<string, int> _copies = new();
    private readonly Dictionary<string, int> _wanted = new();
    private readonly int _act, _goodAttacks, _goodBlocks, _aoe, _draw, _scaling;
    private readonly float _averageCost;

    public Deck(Player player)
    {
        _player = player;
        _cards = player.Deck.Cards.ToList();
        _act = player.RunState.CurrentActIndex + 1;
        List<int> costs = new();
        foreach (CardModel c in _cards)
        {
            string id = c.GetType().Name;
            _copies[id] = _copies.GetValueOrDefault(id) + 1;
            foreach (string tag in Tags(c))
            {
                _tags[tag] = _tags.GetValueOrDefault(tag) + 1;
            }
            foreach (string want in Knowledge.RatingFor(id)?.Wants ?? [])
            {
                _wanted[want] = _wanted.GetValueOrDefault(want) + 1;
            }
            if (c.Type is CardType.Attack or CardType.Skill or CardType.Power)
            {
                costs.Add(Cost(c));
            }
            if (c.Rarity == CardRarity.Basic)
            {
                continue;
            }
            Stats s = Measure(c);
            _goodAttacks += s.Damage >= 7 ? 1 : 0;
            _goodBlocks += s.Block >= 6 ? 1 : 0;
            _aoe += s.Aoe ? 1 : 0;
            _draw += s.Draw > 0 ? 1 : 0;
            _scaling += c.Type == CardType.Power || s.Scales ? 1 : 0;
        }
        _averageCost = costs.Count == 0 ? 1 : (float)costs.Average();
    }

    public int Size => _cards.Count;
    public int Act => _act;
    public IReadOnlyList<CardModel> Cards => _cards;

    // Rough "is this deck ready for elites" measure, 0 to 1.
    public float Strength => Math.Clamp((_goodAttacks * 1.2f + _goodBlocks * 0.6f + _scaling + _draw * 0.5f) / (3f + 3f * _act), 0f, 1f);

    // A reward has to beat this to be worth a deck slot. Bigger decks should be pickier.
    // Thin decks draw their best cards more often: only take a card that clearly helps (players: "skip what doesn't fit").
    public float SkipLine => 52f + Math.Clamp(Size - 15, 0, 16) * 0.8f;

    public static string Grade(float score) => score >= 80 ? "S" : score >= 70 ? "A" : score >= 59 ? "B" : score >= 47 ? "C" : "D";

    // Powers and other scaling cards a deck wants by now. In the bots' Ascension 10 runs, decks with 4 or more
    // Powers won 78% of Act 2 boss fights, with 2 or 3 Powers 54%.
    private int ScalingWanted => !MorePowers ? (_act >= 2 ? _act : 0) : _act switch { 1 => 2, 2 => 4, _ => 5 };

    // Switch for A/B tests (tools/SelfPlay): off brings back the older, smaller target.
    public static bool MorePowers = true;

    public string Needs()
    {
        List<string> needs = new();
        if (_goodAttacks < 3 + _act / 2)
        {
            needs.Add("damage");
        }
        if (_goodBlocks < 1 + _act)
        {
            needs.Add("block");
        }
        if (_aoe == 0)
        {
            needs.Add("AoE");
        }
        if (_draw < 2)
        {
            needs.Add("card draw");
        }
        if (_scaling < ScalingWanted)
        {
            needs.Add("scaling for bosses");
        }
        return string.Join(", ", needs.Take(3));
    }

    public CardScore Score(CardModel card)
    {
        if (card.Type is CardType.Curse or CardType.Status)
        {
            return new CardScore(card, 5, "hurts your deck");
        }
        string id = card.GetType().Name;
        float? taken = Knowledge.CardPickRate(_player.Character.Id.Entry, card.Id.Entry, _act);
        float score = PickScore(card, taken);
        List<(float Weight, string Text)> why = new();
        void Add(float amount, string text)
        {
            amount *= taken == null ? 1f : 0.5f; // how often it's taken already covers much of this
            score += amount;
            why.Add((amount, text));
        }

        Stats s = Measure(card);
        int floor = _player.RunState.TotalFloor;
        bool early = floor <= 9;
        if (s.Damage >= 7 && _goodAttacks < 3)
        {
            Add(early ? 9 : 5, "you need damage");
        }
        if (s.Aoe && _aoe == 0)
        {
            Add(7, "you have no AoE");
        }
        if (s.Block >= 6 && _goodBlocks < 1 + _act)
        {
            Add(early ? 2 : 6, "you need block");
        }
        if (s.Draw > 0 && _draw < 2)
        {
            Add(4, "adds card draw");
        }
        if ((card.Type == CardType.Power || s.Scales) && _scaling < ScalingWanted && floor > 4)
        {
            // Not halved by the pick rate: test fights look one turn ahead and undervalue what pays off later.
            if (MorePowers)
            {
                score += 6;
                why.Add((6, "scales for bosses"));
            }
            else
            {
                Add(7, "scales for bosses");
            }
        }
        else if (card.Type == CardType.Power && floor <= 4)
        {
            Add(-4, "slow this early");
        }

        string[] wants = Knowledge.RatingFor(id)?.Wants ?? [];
        foreach (string want in wants)
        {
            int have = _tags.GetValueOrDefault(want);
            int plenty = want is "attacks" or "skills" ? 8 : want is "block" or "strike" ? 6 : 2;
            if (have >= plenty)
            {
                Add(Math.Min(16, 4 + 2.5f * (have - plenty + 1)), $"works with your {have} {Label(want)} cards");
            }
            else if (have == 0 || plenty > 2)
            {
                Add(-11, $"needs more {Label(want)} cards");
            }
        }
        if (s.Hits >= 2 && _tags.GetValueOrDefault("strength") >= 1)
        {
            Add(6, "multi-hit with your Strength");
        }
        foreach (string tag in Tags(card))
        {
            if (tag is not ("attacks" or "skills") && !wants.Contains(tag) && _wanted.TryGetValue(tag, out int payoffs))
            {
                Add(Math.Min(11, 4 * payoffs), $"feeds your {Label(tag)} payoffs");
            }
        }

        int copies = _copies.GetValueOrDefault(id);
        if (copies > 0)
        {
            Add((card.Type == CardType.Power ? -9 : -4) * copies, $"you already have {copies}");
        }
        if (Cost(card) >= 2 && _averageCost > 1.45f)
        {
            Add(-5, "your deck is already expensive");
        }
        if (card.BaseStarCost > 0)
        {
            int makers = _tags.GetValueOrDefault("stars");
            Add(makers == 0 ? -10 : makers >= 3 ? 3 : -2, makers == 0 ? "you have no Star income" : makers >= 3 ? "you make enough Stars" : "little Star income");
        }

        string reason = string.Join(", ", why.Where(w => Math.Abs(w.Weight) >= 3).OrderByDescending(w => Math.Abs(w.Weight)).Take(2).Select(w => w.Text));
        if (reason.Length == 0)
        {
            reason = taken >= 0.6f ? "strong players usually take it" : taken <= 0.1f ? "strong players rarely take it" : score >= 70 ? "strong card" : score >= 59 ? "solid card" : score >= 47 ? "okay filler" : "weak card";
        }
        return new CardScore(card, Math.Clamp(score, 1, 99), reason);
    }

    // How much a smith would improve this card, scaled by how good the card is.
    public float UpgradeValue(CardModel card)
    {
        if (!card.IsUpgradable)
        {
            return 0;
        }
        float gain = 5;
        try
        {
            CardModel copy = card.CanonicalInstance.ToMutable();
            for (int i = 0; i < card.CurrentUpgradeLevel; i++)
            {
                copy.UpgradeInternal(silent: true);
            }
            float before = Formula(copy);
            copy.UpgradeInternal(silent: true);
            gain = Math.Clamp(Formula(copy) - before, 2, 22);
        }
        catch (Exception)
        {
            // Some cards can't be upgraded outside a run; keep the average gain.
        }
        float importance = Math.Clamp(BaseScore(card) / 60f, 0.3f, 1.4f);
        return gain * importance + (card.Type == CardType.Power ? 3 : 0);
    }

    // Higher = better to remove or transform away.
    public float RemovalValue(CardModel card)
    {
        if (!card.IsRemovable)
        {
            return -1;
        }
        if (card.Type is CardType.Curse or CardType.Status)
        {
            return 100;
        }
        float upgraded = card.IsUpgraded ? 8 : 0;
        if (card.Rarity == CardRarity.Basic && card.Tags.Contains(CardTag.Strike))
        {
            return (_wanted.ContainsKey("strike") ? 45 : 75) - upgraded;
        }
        if (card.Rarity == CardRarity.Basic && card.Tags.Contains(CardTag.Defend))
        {
            return 65 - upgraded;
        }
        return 90 - Score(card).Score;
    }

    private static int Cost(CardModel card) => card.EnergyCost.CostsX ? 2 : Math.Max(0, card.EnergyCost.Canonical);

    private static string Label(string tag) => tag switch
    {
        "selfdamage" => "self-damage", "attacks" => "Attack", "skills" => "Skill", "draw" => "draw", "discard" => "discard",
        "stars" => "Star", _ => char.ToUpperInvariant(tag[0]) + tag[1..]
    };

    private static HashSet<string> Tags(CardModel card)
    {
        HashSet<string> tags = new();
        if (card.Type == CardType.Attack)
        {
            tags.Add("attacks");
        }
        if (card.Type == CardType.Skill)
        {
            tags.Add("skills");
        }
        if (card.Tags.Contains(CardTag.Strike))
        {
            tags.Add("strike");
        }
        if (card.GainsBlock)
        {
            tags.Add("block");
        }
        if (card.Keywords.Contains(CardKeyword.Exhaust))
        {
            tags.Add("exhaust");
        }
        foreach (Knowledge.Op op in Knowledge.ForCard(card.GetType().Name))
        {
            string? tag = op.Kind switch
            {
                "shiv" or "orb" or "summon" or "forge" or "stars" or "arrow" or "exhaust" or "discard" or "draw" => op.Kind,
                "hploss" => "selfdamage",
                "power" => op.Power switch
                {
                    "PoisonPower" or "NoxiousFumesPower" or "CorrosiveWavePower" or "EnvenomPower" => "poison",
                    "StrengthPower" when op.To == "self" => "strength",
                    "DemonFormPower" => "strength",
                    "InfiniteBladesPower" => "shiv",
                    "DoomPower" or "CountdownPower" => "doom",
                    "VulnerablePower" => "vulnerable",
                    "StretchPower" => "stretch",
                    "GenesisPower" or "StarNextTurnPower" => "stars",
                    "FurnacePower" => "forge",
                    "SummonNextTurnPower" => "summon",
                    "StormPower" => "orb",
                    "ToolsOfTheTradePower" => "discard",
                    "InfernoPower" or "CrimsonMantlePower" => "selfdamage",
                    _ => null
                },
                _ => null
            };
            if (tag != null)
            {
                tags.Add(tag);
            }
        }
        return tags;
    }

    private struct Stats
    {
        public float Damage, Block, Draw, Points;
        public int Hits;
        public bool Aoe, Scales;
    }

    private static float BaseScore(CardModel card)
    {
        if (card.Rarity == CardRarity.Basic && (card.Tags.Contains(CardTag.Strike) || card.Tags.Contains(CardTag.Defend)))
        {
            return 28 + (card.IsUpgraded ? 8 : 0);
        }
        Knowledge.Rating? rating = Knowledge.RatingFor(card.GetType().Name);
        return rating == null ? Formula(card) : rating.Value + (card.IsUpgraded ? 6 : 0);
    }

    // From how often a strong player takes the card in this act; our own rating where that isn't known.
    private static float PickScore(CardModel card, float? taken)
    {
        float own = BaseScore(card);
        if (taken == null)
        {
            return own;
        }
        float expert = 34 + 56 * MathF.Pow(taken.Value, 0.75f) + (card.IsUpgraded ? 5 : 0);
        return expert * 0.85f + own * 0.15f;
    }

    // Score from the card's numbers alone: what it does compared with what its cost normally buys.
    private static float Formula(CardModel card)
    {
        Stats s = Measure(card);
        int cost = Cost(card);
        if (s.Points == 0)
        {
            // Nothing measurable (some Powers and odd Skills): average, nudged by rarity and cost.
            return 54 + RarityBonus(card) - cost * 2;
        }
        float price = (cost == 0 ? 3.5f : 7.5f * cost) + Math.Max(0, card.BaseStarCost) * 3f;
        float score = 50 + (s.Points - price) * 2f + RarityBonus(card);
        score += card.Keywords.Contains(CardKeyword.Exhaust) ? -3 : 0;
        score += card.Keywords.Contains(CardKeyword.Ethereal) ? -3 : 0;
        score += card.Keywords.Contains(CardKeyword.Retain) || card.Keywords.Contains(CardKeyword.Innate) ? 3 : 0;
        return Math.Clamp(score, 20, 85);
    }

    private static float RarityBonus(CardModel card) =>
        card.Rarity switch { CardRarity.Uncommon => 2, CardRarity.Rare => 5, CardRarity.Ancient => 14, _ => 0 };

    private static Stats Measure(CardModel card)
    {
        Stats s = new() { Hits = 1 };
        Knowledge.Op[] ops = Knowledge.ForCard(card.GetType().Name);
        DynamicVarSet vars = card.DynamicVars;
        if (ops.Length == 0)
        {
            // Modded or unknown card: go by variable names.
            s.Hits = Math.Max(1, (int)Var(vars, "HitCount"));
            s.Damage = Math.Max(Var(vars, "Damage"), Var(vars, "CalculatedDamage")) * s.Hits;
            s.Block = Math.Max(Var(vars, "Block"), Var(vars, "CalculatedBlock"));
            s.Draw = Var(vars, "Cards");
            s.Aoe = s.Damage > 0 && card.TargetType == TargetType.AllEnemies;
            s.Points = s.Damage * (s.Aoe ? 1.5f : 1f) + s.Block * 1.05f + s.Draw * 4 + Var(vars, "Energy") * 6
                + Math.Min(4, Var(vars, "VulnerablePower")) * 2.5f + Math.Min(4, Var(vars, "WeakPower")) * 2.5f;
            return s;
        }
        foreach (Knowledge.Op op in ops)
        {
            float n = op.Amt.Unknown ? 2 : op.Amt.Var == "#X" ? 2.5f : op.Amt.Var == null ? op.Amt.Number : Var(vars, op.Amt.Var);
            float times = Count(op.Times, vars) * Count(op.Hits, vars);
            bool ostyCheck = op.Osty || op.Amt.Var == "OstyDamage";
            n *= times * (op.Conditional && !ostyCheck ? 0.65f : 1f);
            bool many = op.To == "enemies" || (op.Kind == "dmg" && op.To == "other");
            switch (op.Kind)
            {
                case "dmg":
                    s.Damage += n;
                    s.Hits = Math.Max(s.Hits, (int)times);
                    s.Aoe |= many;
                    s.Points += n * (many ? 1.5f : op.To == "random" ? 0.9f : 1f);
                    break;
                case "block":
                    s.Block += n;
                    s.Points += n * 1.05f;
                    break;
                case "draw":
                    s.Draw += n;
                    s.Points += n * 4f;
                    break;
                case "summon":
                    s.Block += n;
                    s.Points += n * 1.2f;
                    break;
                case "shiv":
                    s.Damage += n * 4;
                    s.Points += n * 3.8f;
                    break;
                case "energy": s.Points += n * 6f; break;
                case "stars": s.Points += n * 3f; break;
                case "hploss": s.Points -= n; break;
                case "heal": s.Points += n * 1.2f; break;
                case "maxhp": s.Points += n * 2f; break;
                case "gold": s.Points += 4; break;
                case "orb": s.Points += 6f * Math.Max(1, n); break;
                case "forge": s.Points += n * 0.9f; break;
                case "evoke": s.Points += 4; break;
                case "stun": s.Points += 14; break;
                case "upgrade" or "choose": s.Points += 1.5f; break;
                case "addcard" or "autoplay": s.Points += 4; break;
                case "power":
                    s.Points += PowerPoints(op, n);
                    s.Scales |= op.Power is "PoisonPower" or "FocusPower" || (op.To == "self" && op.Power is "StrengthPower" or "DexterityPower");
                    break;
            }
        }
        return s;
    }

    private static float PowerPoints(Knowledge.Op op, float n)
    {
        float many = op.To is "enemies" or "other" ? 1.5f : 1f;
        bool self = op.To == "self";
        return op.Power switch
        {
            "VulnerablePower" => Math.Min(4, n) * 2.5f * many,
            "WeakPower" => Math.Min(4, n) * 2.3f * many,
            "PoisonPower" => n * 1.6f * many,
            "DoomPower" => n * 0.75f * many,
            "StrengthPower" when self => n * 7f,
            "DexterityPower" when self => n * 6.5f,
            "FocusPower" => n * 7f,
            "PlatingPower" or "ThornsPower" => n * 3f,
            "VigorPower" or "AimPower" or "StretchPower" or "BlockNextTurnPower" => n * 0.85f,
            "IntangiblePower" => n * 16f,
            "BufferPower" => n * 13f,
            "EnergyNextTurnPower" => n * 5f,
            "DrawCardsNextTurnPower" => n * 3.5f,
            "StarNextTurnPower" => n * 2.5f,
            "RetainHandPower" => 3f,
            "NoDrawPower" or "NoBlockPower" => -3f,
            _ => 4f
        };
    }

    private static float Count(Knowledge.Amount? a, DynamicVarSet vars) =>
        a == null ? 1 : a.Unknown || a.Var == "#X" ? 2.5f : a.Var == null ? a.Number : Math.Max(1, Var(vars, a.Var));

    // Value outside combat. Formulas (like "6 + 2 per Strike") assume the bonus applies a few times.
    private static float Var(DynamicVarSet vars, string name)
    {
        if (!vars.TryGetValue(name, out DynamicVar? v))
        {
            return 0;
        }
        if (v is not CalculatedVar)
        {
            return (float)v.BaseValue;
        }
        float start = vars.TryGetValue("CalculationBase", out DynamicVar? b) ? (float)b.BaseValue : 0;
        float extra = vars.TryGetValue("ExtraDamage", out DynamicVar? x) || vars.TryGetValue("CalculationExtra", out x) ? (float)x.BaseValue : 0;
        return start + extra * (v is CalculatedHitCountVar ? 2.5f : start == 0 ? 8 : 3);
    }
}
