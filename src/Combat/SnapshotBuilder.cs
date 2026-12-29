using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.ValueProps;

namespace SpireCoach.Combat;

// Reads the live fight into a Snapshot. Runs on the main thread and only reads: numbers come from
// the same preview calls the game uses to draw card text, on copies of the card's variables.
// Everything read here is visible to the player (the draw pile's order is never looked at).
public static class SnapshotBuilder
{
    // The cards and creatures behind the snapshot's indices, for showing the plan on screen.
    // A null card is a potion.
    public sealed record Result(Snapshot Snapshot, List<CardModel?> Cards, List<Creature> Enemies);

    public static Result? Build(Player player)
    {
        ICombatState? combat = player.Creature.CombatState;
        PlayerCombatState? mine = player.PlayerCombatState;
        if (combat == null || mine == null)
        {
            return null;
        }
        Creature me = player.Creature;
        List<Creature> enemies = combat.Enemies.Where(e => e.IsAlive || Power(e, "ReattachPower") > 0).ToList();
        RoomType room = player.RunState.CurrentRoom?.RoomType ?? RoomType.Monster;
        Snapshot s = new()
        {
            Hp = me.CurrentHp, MaxHp = me.MaxHp, Block = me.Block, Energy = mine.Energy, Stars = mine.Stars,
            OstyHp = player.IsOstyAlive ? player.Osty!.CurrentHp : 0,
            Weak = Power(me, "WeakPower") > 0, MeasuredFrail = Power(me, "FrailPower") > 0, MeasuredVulnerable = Power(me, "VulnerablePower") > 0,
            WeakTurns = Power(me, "WeakPower"), FrailTurns = Power(me, "FrailPower"), VulnerableTurns = Power(me, "VulnerablePower"),
            Intangible = Power(me, "IntangiblePower"),
            Buffer = Power(me, "BufferPower"),
            OrbSlots = mine.OrbQueue.Capacity,
            Orbs = mine.OrbQueue.Orbs.Select(o => new Orb { Type = o.GetType().Name, Passive = (float)o.PassiveVal, Evoke = (float)o.EvokeVal }).ToList(),
            EndTurnBlock = Power(me, "PlatingPower"),
            BlockPerCard = Power(me, "AfterimagePower"),
            BlockPerAttack = Power(me, "RagePower"),
            KeepsBlock = Power(me, "BarricadePower") > 0 || Power(me, "BlurPower") > 0,
            CannotDraw = Power(me, "NoDrawPower") > 0,
            CannotBlock = Power(me, "NoBlockPower") > 0,
            EndTurnDamage = Power(me, "ConstrictPower") + Power(me, "MagicBombPower") + Power(me, "DisintegrationPower")
                + me.Powers.OfType<InsatiableDominionPower>().Sum(p => p.DynamicVars.Damage.IntValue),
            EndTurnHpLoss = Power(me, "DemisePower"),
            Sandpit = enemies.SelectMany(e => e.Powers).Where(p => p.GetType().Name == "SandpitPower" && (p.Target == null || p.Target == me)).Select(p => p.Amount).DefaultIfEmpty(0).Min(),
            Gambit = Power(me, "TheGambitPower") > 0,
            HandSpace = 10 - mine.Hand.Cards.Count,
            ShivDamage = 4 + Power(me, "StrengthPower") ,
            Act = player.RunState.CurrentActIndex + 1, Dread = MegaCrit.Sts2.Core.Runs.RunManager.Instance.IsDread(),
            // Dominions in Dread: next turn's damage grows by 1, a Wither comes every turn, debuffs come next turn.
            Miasma = me.Powers.OfType<InsatiableDominionPower>().Sum(p => p.DynamicVars.Damage.IntValue),
            WitherDraw = Power(me, "AeonglassDominionPower") > 0 ? 3 : 0,
            ComingDebuff = Power(me, "YouAreMinePower"), ComingSap = Power(me, "LagavulinMatriarchDominionPower"),
            Boss = room == RoomType.Boss, Elite = room == RoomType.Elite, MoreToCome = room == RoomType.Boss && BossFollows(player)
        };
        foreach (Creature e in enemies)
        {
            s.Enemies.Add(ReadEnemy(e, combat));
        }
        s.MaxEnergy = mine.MaxEnergy;
        Relics.Read(player, s, fighting: true);
        // Knowledge Demon's curses: fewer cards drawn, and at most a few cards played each turn.
        s.HandDraw = Math.Max(0, s.HandDraw - Power(me, "MindRotPower"));
        if (Power(me, "SlothPower") is > 0 and int most)
        {
            s.Charms.MostCards = Math.Min(s.Charms.MostCards, most);
        }
        s.PotionsDrunk = CombatManager.Instance.History.Entries.OfType<MegaCrit.Sts2.Core.Combat.History.Entries.PotionUsedEntry>().Count(p => p.HappenedThisTurn(combat));
        foreach (PowerModel power in me.Powers.Where(p => Engine.Knows(p.GetType().Name)))
        {
            Engine.Add(s.Engine, power.GetType().Name, power.Amount, 0);
        }
        // Those are part of the maximum energy already.
        s.Engine[(int)Lasting.Energy] -= Power(me, "PyrePower") + Power(me, "FriendshipPower") + Power(me, "DemesnePower");
        s.Doom = Power(me, "DoomPower");
        s.PlayedCards = CombatManager.Instance.History.CardPlaysStarted.Count(c => c.HappenedThisTurn(combat) && c.CardPlay.IsFirstInSeries && c.Actor == me);
        s.Teammates = player.RunState.Players.Count(p => p != player && p.Creature.IsAlive);
        s.StrengthPerTurn = Power(me, "DemonFormPower");
        s.PoisonPerTurn = Power(me, "NoxiousFumesPower");
        s.NextEnergy = Power(me, "EnergyNextTurnPower");
        s.NextDraw = Power(me, "DrawCardsNextTurnPower");
        s.NextBlock = Power(me, "BlockNextTurnPower");
        // Only which cards are in the piles, which the game shows too; sorted so the real order can't leak in.
        s.DrawPile = ReadPile(mine.DrawPile);
        s.DiscardPile = ReadPile(mine.DiscardPile);

        List<Playable> ReadPile(CardPile pile) => pile.Cards
            .Select(c => Held(WithDexterity(ReadCard(c, player, combat, enemies)) ?? new Playable { Name = c.Title, Id = c.GetType().Name, Key = "unplayable", Cost = 99, Kind = CardKind.Other }, c))
            .OrderBy(p => p.Key, StringComparer.Ordinal).ToList();

        // Cards that hurt when you still hold them at the end of the turn.
        static Playable Held(Playable p, CardModel c)
        {
            if (c.HasTurnEndInHandEffect)
            {
                p.HeldDamage = c.DynamicVars.TryGetValue("Damage", out DynamicVar? burn) ? burn.IntValue : 0;
                p.HeldHpLoss = c.DynamicVars.TryGetValue("HpLoss", out DynamicVar? loss) ? loss.IntValue : 0;
            }
            p.Ethereal |= c.Keywords.Contains(CardKeyword.Ethereal);
            return p;
        }

        // The game only previews Dexterity for cards in hand.
        Playable? WithDexterity(Playable? p)
        {
            foreach (Effect e in p?.Effects.Where(e => e.Kind == Fx.Block) ?? [])
            {
                e.Amount = Math.Max(0, e.Amount + Power(me, "DexterityPower"));
            }
            return p;
        }

        List<CardModel?> cards = new();
        foreach (CardModel card in mine.Hand.Cards)
        {
            int heldDamage = card.HasTurnEndInHandEffect && card.DynamicVars.TryGetValue("Damage", out DynamicVar? burn) ? burn.IntValue : 0;
            int heldHpLoss = !card.HasTurnEndInHandEffect ? 0 : card.DynamicVars.TryGetValue("HpLoss", out DynamicVar? loss) ? loss.IntValue : card is Regret ? mine.Hand.Cards.Count : 0;
            Playable? p = ReadCard(card, player, combat, enemies);
            if (p == null)
            {
                s.EndTurnDamage += heldDamage;
                s.EndTurnHpLoss += heldHpLoss;
            }
            else
            {
                p.HeldDamage = heldDamage;
                p.HeldHpLoss = heldHpLoss;
            }
            Add(p, card);
        }
        if (player.CanUseOrRemovePotions)
        {
            // What a potion is worth keeping for later, in HP. With full slots the next one found would be wasted.
            float cost = (s.Boss ? 1f : s.Elite ? 5f : 11f) * (player.HasOpenPotionSlots ? 1f : 0.6f);
            s.PotionsFull = !player.HasOpenPotionSlots;
            int open = player.PotionSlots.Count(p => p == null);
            foreach (PotionModel potion in player.Potions)
            {
                Add(ByRule(potion, mine, open) is { } drink and not Drink.Calculated ? new Playable
                {
                    Name = potion.Title.GetFormattedText(), Id = potion.GetType().Name, Key = "potion|" + potion.GetType().Name, Kind = CardKind.Potion,
                    NeedsTarget = potion.TargetType == TargetType.AnyEnemy, Drink = drink
                } : ReadPotion(potion, enemies, cost), null);
            }
        }
        return new Result(s, cards, enemies);

        void Add(Playable? p, CardModel? card)
        {
            if (p != null)
            {
                p.Slot = cards.Count;
                s.Cards.Add(p);
                cards.Add(card);
            }
        }
    }

    // The last act has two bosses in a row on high Ascension. Tools can override it.
    public static bool? BossAhead;

    private static bool BossFollows(Player player) => BossAhead ??
        player.RunState.Map.SecondBossMapPoint is { } second && player.RunState.CurrentMapCoord != second.coord;

    public static int Power(Creature c, string className) =>
        c.Powers.Where(p => p.GetType().Name == className).Sum(p => p.Amount);

    private static Enemy ReadEnemy(Creature e, ICombatState combat)
    {
        Enemy enemy = new()
        {
            Name = e.Name, Hp = e.CurrentHp, MaxHp = e.MaxHp, Block = e.Block,
            Vulnerable = Power(e, "VulnerablePower"), Weak = Power(e, "WeakPower"), Poison = Power(e, "PoisonPower"),
            Doom = Power(e, "DoomPower"), Artifact = Power(e, "ArtifactPower"),
            Minion = e.IsSecondaryEnemy, Hittable = e.IsHittable,
            HitCap = Power(e, "HardToKillPower"), Intangible = Power(e, "IntangiblePower"), Flickers = Power(e, "NemesisPower") > 0,
            Regrow = Power(e, "ReattachPower"), Down = e.Monster?.NextMove.Id == "REATTACH_MOVE" ? 1 : 0,
            Eruption = Power(e, "SteamEruptionPower"), Bomb = e.CurrentHp > 100_000_000,
            Slippery = Power(e, "SlipperyPower"), Plating = Power(e, "PlatingPower"),
            CurlUp = Power(e, "CurlUpPower"), Thorns = Power(e, "ThornsPower"),
            JunkPerHit = Power(e, "PersonalHivePower"), Enrage = Power(e, "EnragePower"),
            Explosive = Power(e, "ExplosivePower"), Growth = Power(e, "RitualPower") + Power(e, "TerritorialPower")
        };
        if (e.Powers.FirstOrDefault(p => p.GetType().Name == "HardenedShellPower") is { } shell)
        {
            enemy.TurnCap = shell.DisplayAmount; // what's left of it this turn
        }
        if (e.Powers.FirstOrDefault(p => p is SkittishPower) is SkittishPower { HasGainedBlockThisTurn: false } skittish)
        {
            enemy.CurlUp = skittish.Amount;
        }
        if (Power(e, "AdaptablePower") > 0)
        {
            bool dread = MegaCrit.Sts2.Core.Runs.RunManager.Instance.IsDread();
            enemy.Then = e.MaxHp < 180 ? DeckLab.SecondForm(e.MaxHp > 105, dread) : DeckLab.ThirdForm(e.MaxHp > 205, dread);
        }
        enemy.MeasuredVulnerable = enemy.Vulnerable > 0;
        enemy.MeasuredWeak = enemy.Weak > 0;
        if (e.Monster != null)
        {
            EnemyMove now = ReadMove(e.Monster.NextMove, e, combat);
            enemy.HitDamage = now.Damage;
            enemy.HitCount = now.Hits;
            ReadPattern(enemy, e, combat);
        }
        return enemy;
    }

    private static EnemyMove ReadMove(MoveState move, Creature e, ICombatState combat)
    {
        bool dread = MegaCrit.Sts2.Core.Runs.RunManager.Instance.IsDread();
        EnemyMove m = new()
        {
            Steam = e.Monster is MegaCrit.Sts2.Core.Models.Monsters.WaterfallGiant ? (dread ? 4 : 3) : 0,
            Fade = e.Monster is MegaCrit.Sts2.Core.Models.Monsters.SoulFysh && move.Id == "FADE_MOVE" ? 1 : 0,
            ToDraw = dread && e.Monster is MegaCrit.Sts2.Core.Models.Monsters.Aeonglass, // its Withers go into the draw pile
            Sandpit = e.Monster is MegaCrit.Sts2.Core.Models.Monsters.TheInsatiable && move.Id == "LIQUIFY_GROUND_MOVE" ? (dread ? 3 : 4) : 0
        };
        foreach (AbstractIntent intent in move.Intents)
        {
            switch (intent)
            {
                case AttackIntent attack:
                    int single = attack.GetSingleDamage(combat.Allies, e);
                    int repeats = Math.Max(1, attack.Repeats);
                    // Two different attacks in one move: average the hits, rounding up.
                    int total = m.Damage * m.Hits + single * repeats;
                    m.Hits += repeats;
                    m.Damage = (total + m.Hits - 1) / m.Hits;
                    break;
                case BuffIntent:
                    m.Strength = Known("strength");
                    break;
                case HealIntent:
                    m.Heal = Known("heal");
                    break;
                case DefendIntent:
                    m.Block = Known("block") is > 0 and int block ? block : 10;
                    break;
                case StatusIntent status:
                    m.Junk = status.CardCount;
                    m.Card = m.Sandpit > 0 ? StatusCard.Escape : (StatusCard)Known("card");
                    break;
            }
        }
        (m.Weak, m.Frail, m.Vulnerable) = (Known("weak"), Known("frail"), Known("vulnerable"));
        (m.SapStrength, m.SapDexterity) = (Known("sapstrength"), Known("sapdexterity"));
        m.ForMinions = move.Id == "BURN_BRIGHT_FOR_ME_MOVE";
        return m;

        int Known(string what) => Knowledge.MoveEffect(e.Monster!.GetType().Name, move.Id, what);
    }

    // Which move follows which. Where the game rolls dice, all options are listed as possible.
    private static void ReadPattern(Enemy enemy, Creature e, ICombatState combat)
    {
        if (e.Monster?.MoveStateMachine is not { } machine)
        {
            return;
        }
        Dictionary<string, int> index = new();
        List<MoveState> moves = machine.States.Values.OfType<MoveState>().ToList();
        if (!moves.Contains(e.Monster.NextMove))
        {
            moves.Add(e.Monster.NextMove); // stunned and similar one-off moves
        }
        foreach (MoveState move in moves)
        {
            index[move.Id] = enemy.Moves.Count;
            enemy.Moves.Add(ReadMove(move, e, combat));
        }
        foreach (MoveState move in moves)
        {
            Follow(move.FollowUpState?.Id ?? move.FollowUpStateId, enemy.Moves[index[move.Id]].Next, 0);
        }
        enemy.Move = index[e.Monster.NextMove.Id];

        void Follow(string? id, List<int> next, int depth)
        {
            if (id == null || depth > 4 || !machine.States.TryGetValue(id, out MonsterState? state))
            {
                return;
            }
            switch (state)
            {
                case MoveState when index.TryGetValue(id, out int i):
                    next.Add(i);
                    break;
                case RandomBranchState random:
                    random.States.ForEach(s => Follow(s.stateId, next, depth + 1));
                    break;
                case ConditionalBranchState:
                    // Which branch applies can change by then, so count every one.
                    foreach (object branch in (System.Collections.IEnumerable)HarmonyLib.Traverse.Create(state).Property("States").GetValue())
                    {
                        Follow(HarmonyLib.Traverse.Create(branch).Field("id").GetValue<string>(), next, depth + 1);
                    }
                    break;
            }
        }
    }

    // A deck card outside of a fight, with its printed numbers. Null if it can't be played.
    public static Playable? ReadDeckCard(CardModel card, Player player)
    {
        try
        {
            return card.Keywords.Contains(CardKeyword.Unplayable) ? null : ReadCard(card, player, null, new List<Creature>());
        }
        catch (Exception)
        {
            return null; // some cards only work inside a fight
        }
    }

    private static Playable? ReadCard(CardModel card, Player player, ICombatState? combat, List<Creature> enemies)
    {
        UnplayableReason reason = UnplayableReason.None;
        if (combat != null)
        {
            card.CanPlay(out reason, out _);
        }
        // Not enough energy right now is fine: another card in the plan may provide it.
        if ((reason & ~(UnplayableReason.EnergyCostTooHigh | UnplayableReason.StarCostTooHigh)) != 0)
        {
            return null;
        }
        string id = card.GetType().Name;
        DynamicVarSet vars = card.DynamicVars.Clone(card);
        card.UpdateDynamicVarPreview(CardPreviewMode.Normal, null, vars);
        bool glows = combat != null && card.ShouldGlowGold;
        Playable p = new()
        {
            Name = card.Title, Id = id, Cost = card.EnergyCost.GetAmountToSpend(), CostsX = card.EnergyCost.CostsX,
            StarCost = Math.Max(0, card.GetStarCostWithModifiers()),
            NeedsTarget = card.TargetType == TargetType.AnyEnemy,
            Retain = card.Keywords.Contains(CardKeyword.Retain), Ethereal = card.Keywords.Contains(CardKeyword.Ethereal),
            OnlyFirstSkill = card.Type == CardType.Skill && Power(player.Creature, "SmoggyPower") > 0,
            OnlyFirstCard = card.Affliction?.GetType().Name == "Ringing",
            OnlyOneBound = card.Affliction?.GetType().Name == "Bound",
            Exhausts = card.Keywords.Contains(CardKeyword.Exhaust), Boosted = glows,
            OstyRead = combat != null && player.IsOstyAlive ? (id == "Protector" ? player.Osty!.MaxHp : player.Osty!.CurrentHp) : 0,
            Kind = card.Type switch { CardType.Attack => CardKind.Attack, CardType.Skill => CardKind.Skill, CardType.Power => CardKind.Power, _ => CardKind.Other }
        };

        Knowledge.Op[] ops = Knowledge.ForCard(id);
        if (ops.Length == 0)
        {
            AddGenericEffects(p, vars, card, player, combat, enemies);
        }
        foreach (Knowledge.Op op in ops)
        {
            // A condition the game highlights in gold is met; otherwise assume the bonus won't happen.
            // Osty attacks are wrapped in "is Osty alive", which NeedsOsty covers instead.
            bool osty = op.Osty || op.Amt.Var == "OstyDamage";
            bool checkable = Conditions.TryGetValue(id, out string? needs);
            if (op.Conditional && !glows && !osty && !checkable)
            {
                continue;
            }
            p.NeedsOsty |= osty;
            Effect? e = Translate(op, vars, card.TargetType, p);
            if (e != null && op.Conditional && checkable)
            {
                e.Needs = needs!;
            }
            if (e == null)
            {
                p.Makes += op.Kind == "addcard" ? 1 : 0;
                p.ExtraValue += op.Kind is "addcard" or "autoplay" ? 3f : op.Kind == "upgrade" ? 1.5f : 0f;
                continue;
            }
            if (e.Kind == Fx.Damage)
            {
                FillDamage(e, op.Amt.Var, vars, card, player, combat, enemies);
            }
            p.Effects.Add(e);
        }
        if (Creates.TryGetValue(id, out (StatusCard Card, int Count, bool ToDraw) made))
        {
            (p.Adds, p.AddsCount, p.AddsToDraw) = made;
        }
        if (Gives.TryGetValue(id, out int given))
        {
            p.Effects.Add(new Effect { Kind = Fx.Draw, Amount = given });
        }
        if (card.Affliction?.GetType().Name == "Galvanized")
        {
            p.Effects.Add(new Effect { Kind = Fx.HpLoss, Amount = card.Affliction.Amount });
        }
        List<Effect> once = p.Effects.ToList();
        for (int i = 0; i < card.GetEnchantedReplayCount(); i++)
        {
            p.Effects.AddRange(once);
        }
        if (p.Kind == CardKind.Power && !p.Effects.Any(e => e.Kind == Fx.Power && Engine.Knows(e.Power)))
        {
            // Long-term buffs the planner has no exact rule for still differ a lot in strength.
            p.ExtraValue += ((Knowledge.RatingFor(id)?.Value ?? 55f) - 55f) * 0.25f;
        }
        else if (p.Kind == CardKind.Other)
        {
            p.ExtraValue += p.Exhausts ? 1f : 0f;
        }
        p.Key = $"{id}|{card.CurrentUpgradeLevel}|{p.Cost}|{p.StarCost}|{card.Enchantment?.GetType().Name}|"
            + string.Join(',', p.Effects.Select(x => x.PerEnemy == null ? x.Amount : x.PerEnemy.Sum()));
        return p;
    }

    // Cards that put others in your piles: which, how many, and whether into the draw pile.
    private static readonly Dictionary<string, (StatusCard Card, int Count, bool ToDraw)> Creates = new()
    {
        ["Anger"] = (StatusCard.Copy, 1, false), ["Undeath"] = (StatusCard.Copy, 1, false), ["CollisionCourse"] = (StatusCard.Debris, 1, false),
        ["CrashLanding"] = (StatusCard.Debris, 6, false), ["BoostAway"] = (StatusCard.Dazed, 1, false), ["Turbo"] = (StatusCard.Dazed, 1, false),
        ["FightThrough"] = (StatusCard.Wound, 2, false), ["Overclock"] = (StatusCard.Burn, 1, false), ["GraveWarden"] = (StatusCard.Soul, 1, true),
        ["Reave"] = (StatusCard.Soul, 1, true), ["Dirge"] = (StatusCard.Soul, 3, true), ["Severance"] = (StatusCard.Soul, 3, true)
    };

    // Cards that give random cards right away, as if you had drawn them.
    private static readonly Dictionary<string, int> Gives = new() { ["ManifestAuthority"] = 1, ["InfernalBlade"] = 1, ["WhiteNoise"] = 1, ["BundleOfJoy"] = 3 };

    // Conditions the planner can check itself, and ones that nearly always hold.
    private static readonly Dictionary<string, string> Conditions = new()
    {
        ["Dualcast"] = "", ["Ftl"] = "", ["Fetch"] = "", ["BubbleBubble"] = "Poison", ["MoltenFist"] = "Vulnerable", ["GoForTheEyes"] = "Attack"
    };

    private static Drink ByRule(PotionModel potion, PlayerCombatState mine, int openSlots)
    {
        if (potion.IsQueued || !potion.PassesCustomUsabilityCheck)
        {
            return Drink.Calculated;
        }
        IReadOnlyList<CardModel> hand = mine.Hand.Cards;
        bool room = hand.Count < CardPile.MaxCardsInHand;
        return potion.GetType().Name switch
        {
            "FruitJuice" => Drink.Always,
            "AttackPotion" or "SkillPotion" or "PowerPotion" or "ColorlessPotion" or "OrobicAcid" or "CosmicConcoction" or "BottledSong" or "PotOfGhouls" when room => Drink.Early,
            "PowderedDemise" or "PotionOfCapacity" or "SoldiersStew" or "DistilledChaos" => Drink.Early,
            "BlessingOfTheForge" when hand.Count(c => c.IsUpgradable) >= 4 => Drink.Early,
            "TouchOfInsanity" when hand.Any(c => !c.EnergyCost.CostsX && c.EnergyCost.GetAmountToSpend() >= 2) => Drink.Early,
            "EntropicBrew" when openSlots >= 1 => Drink.Early,
            "DropletOfPrecognition" when room && mine.DrawPile.Cards.Count > 0 => Drink.Early,
            "LiquidMemories" when room && mine.DiscardPile.Cards.Count > 0 => Drink.Early,
            "GamblersBrew" when hand.Count >= 4 => Drink.Trouble,
            _ => Drink.Calculated
        };
    }

    private static Playable? ReadPotion(PotionModel potion, List<Creature> enemies, float cost)
    {
        string id = potion.GetType().Name;
        Knowledge.Op[] ops = Knowledge.ForPotion(id);
        if (ops.Length == 0 || potion.IsQueued || !potion.PassesCustomUsabilityCheck)
        {
            return null;
        }
        bool targetsEnemy = potion.TargetType == TargetType.AnyEnemy;
        Playable p = new()
        {
            Name = potion.Title.GetFormattedText(), Id = id, Key = "potion|" + id, Kind = CardKind.Potion,
            NeedsTarget = targetsEnemy, PotionCost = cost
        };
        foreach (Knowledge.Op op in ops)
        {
            Effect? e = op.Conditional ? null : Translate(op, potion.DynamicVars, potion.TargetType, p);
            if (e == null)
            {
                continue;
            }
            // Potions say "target" both for enemies and for the player drinking them.
            bool allEnemies = potion.TargetType == TargetType.AllEnemies || op.To == "enemies";
            e.Scope = e.Kind is not (Fx.Damage or Fx.Power) ? Scope.Self
                : targetsEnemy ? Scope.Target
                : allEnemies || e.Kind == Fx.Damage ? Scope.AllEnemies : Scope.Self;
            if (op.Amt.Var == "HealPercent")
            {
                e.Amount *= potion.Owner.Creature.MaxHp / 100f;
            }
            p.Effects.Add(e);
        }
        return p.Effects.Count == 0 ? null : p;
    }

    // Modded cards, or cards added after effects.json was generated: go by the named variables.
    private static void AddGenericEffects(Playable p, DynamicVarSet vars, CardModel card, Player player, ICombatState? combat, List<Creature> enemies)
    {
        Scope scope = card.TargetType switch { TargetType.AllEnemies => Scope.AllEnemies, TargetType.RandomEnemy => Scope.RandomEnemy, _ => Scope.Target };
        bool hitsEnemies = scope != Scope.Target || p.NeedsTarget;
        int hits = vars.TryGetValue("HitCount", out DynamicVar? h) || vars.TryGetValue("Repeat", out h) ? Math.Max(1, (int)h.PreviewValue) : 1;
        foreach ((string name, DynamicVar v) in vars)
        {
            Effect? e = name switch
            {
                "Damage" or "CalculatedDamage" when hitsEnemies =>
                    new Effect { Kind = Fx.Damage, Scope = scope, Hits = hits, HitsAreX = p.CostsX },
                "Block" or "CalculatedBlock" => new Effect { Kind = Fx.Block },
                "Cards" => new Effect { Kind = Fx.Draw },
                "Energy" => new Effect { Kind = Fx.Energy },
                "HpLoss" => new Effect { Kind = Fx.HpLoss },
                "WeakPower" or "VulnerablePower" or "PoisonPower" or "DoomPower" when hitsEnemies =>
                    new Effect { Kind = Fx.Power, Scope = scope, Power = name },
                "StrengthPower" or "DexterityPower" when card.TargetType == TargetType.Self =>
                    new Effect { Kind = Fx.Power, Scope = Scope.Self, Power = name },
                _ => null
            };
            if (e == null)
            {
                continue;
            }
            e.Amount = (float)v.PreviewValue;
            if (e.Kind == Fx.Damage)
            {
                FillDamage(e, name, vars, card, player, combat, enemies);
            }
            p.Effects.Add(e);
        }
        if (p.Effects.Count == 0)
        {
            p.ExtraValue = 4f;
        }
    }

    private static Effect? Translate(Knowledge.Op op, DynamicVarSet vars, TargetType targetType, Playable p)
    {
        Fx kind = op.Kind switch
        {
            "dmg" => Fx.Damage, "block" => Fx.Block, "power" => Fx.Power, "draw" => Fx.Draw, "energy" => Fx.Energy,
            "stars" => Fx.Stars, "hploss" => Fx.HpLoss, "heal" => Fx.Heal, "orb" => Fx.Orb, "evoke" => Fx.Evoke,
            "orbslot" => Fx.Power, "summon" => Fx.Summon, "forge" => Fx.Forge, "shiv" => Fx.Shiv, "stun" => Fx.Stun, _ => Fx.Other
        };
        if (kind == Fx.Other)
        {
            return null;
        }
        Effect e = new() { Kind = kind, Power = op.Kind == "orbslot" ? "OrbSlots" : op.Power, AmountIsX = op.Amt.Var == "#X" || (op.Amt.Unknown && p.CostsX) };
        // Block from a formula the generator couldn't read is usually exposed as CalculatedBlock.
        e.Amount = e.AmountIsX ? 1
            : op.Amt.Unknown ? kind == Fx.Block && vars.TryGetValue("CalculatedBlock", out DynamicVar? cb) ? (float)cb.PreviewValue : 1
            : Value(op.Amt, vars);
        if (op.Hits != null)
        {
            e.HitsAreX = op.Hits.Var == "#X";
            e.Hits = op.Hits.Unknown
                ? vars.TryGetValue("CalculatedHits", out DynamicVar? ch) ? (int)ch.PreviewValue : 1
                : Math.Max(0, (int)Value(op.Hits, vars));
        }
        if (op.Times != null)
        {
            e.HitsAreX |= op.Times.Var == "#X";
            e.Hits = op.Times.Unknown ? 1 : Math.Max(0, (int)Value(op.Times, vars));
        }
        bool enemyCard = targetType is TargetType.AnyEnemy or TargetType.AllEnemies or TargetType.RandomEnemy;
        e.Scope = op.To switch
        {
            "target" when p.NeedsTarget => Scope.Target,
            "target" or "other" => enemyCard || kind == Fx.Damage ? Scope.AllEnemies : Scope.Self,
            "random" => Scope.RandomEnemy,
            "enemies" => targetType == TargetType.RandomEnemy ? Scope.RandomEnemy : Scope.AllEnemies,
            _ => Scope.Self
        };
        // Strength given to an enemy by an X card with an unreadable amount is always a loss (Malaise).
        if (kind == Fx.Power && op.Power == "StrengthPower" && e.Scope != Scope.Self && op.Amt.Unknown)
        {
            e.Amount = -1;
        }
        return e;
    }

    private static float Value(Knowledge.Amount a, DynamicVarSet vars)
    {
        if (a.Var == null)
        {
            return a.Number;
        }
        float v = vars.TryGetValue(a.Var, out DynamicVar? found) ? (float)found.PreviewValue : 0;
        return a.Negative ? -v : v;
    }

    private static void FillDamage(Effect e, string? varName, DynamicVarSet vars, CardModel card, Player player, ICombatState? combat, List<Creature> enemies)
    {
        DynamicVar? v = varName != null && vars.TryGetValue(varName, out DynamicVar? found) ? found : null;
        ValueProp props = v switch { DamageVar d => d.Props, CalculatedDamageVar c => c.Props, OstyDamageVar o => o.Props, _ => ValueProp.Move };
        e.Powered = props.IsPoweredAttack();
        e.Unblockable = props.HasFlag(ValueProp.Unblockable);
        bool fromOsty = v is OstyDamageVar or CalculatedDamageVar { IsFromOsty: true };
        Creature? dealer = fromOsty ? player.Osty : player.Creature;
        if (combat == null)
        {
            e.PerEnemy = Enumerable.Repeat((float)(v?.BaseValue ?? (decimal)e.Amount), DeckLab.MostEnemies).ToArray();
            return;
        }
        e.PerEnemy = new float[enemies.Count];
        for (int i = 0; i < enemies.Count; i++)
        {
            decimal amount = v is CalculatedVar calc ? calc.Calculate(enemies[i]) : v?.BaseValue ?? (decimal)e.Amount;
            amount = Hook.ModifyDamage(player.RunState, combat, enemies[i], dealer, amount, props, card, null,
                ModifyDamageHookType.All, CardPreviewMode.None, out _);
            e.PerEnemy[i] = (float)Math.Floor(Math.Max(0m, amount));
        }
    }
}
