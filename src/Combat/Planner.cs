namespace SpireCoach.Combat;

// Searches orders of playing the hand and picks the one that leaves the best position.
// Beam search: keep the most promising partial turns, extend each by one card, repeat.
public static partial class Planner
{
    private const int BeamWidth = 350;
    private const int MaxDepth = 14;

    // Rules of thumb, tuned with tools/Arena: what things are worth against 1 HP at full health.
    public sealed class Weights
    {
        public float Damage = 0.55f, Threat = 0.5f, Kill = 0.6f;
        public float Hp = 1f, LowHp = 1.3f;
        // How much the future counts, and how long fights are taken to last.
        public float Future = 1f, Length = 1f, MostTurns = 8f;

        public Weights Copy() => (Weights)MemberwiseClone();
    }

    public static Weights Normal = new(), AtBoss = new();

    private static Weights For(Snapshot snap) => snap.Boss ? AtBoss : Normal;

    private sealed class State
    {
        public long Played;
        public int Energy, Stars, Block, HpLost, Osty, Intangible, Buffer, Attacks, Cards, Skills, Powers, BlockCards, Rainbows, Bound, Escapes;
        public float Strength, Dexterity, Vigor;
        // The part of Strength and Dexterity that is gone next turn.
        public float PassingStrength, PassingDexterity;
        public float StrengthPerTurn, PoisonPerTurn, DamagePerTurn;
        public int NextEnergy, NextDraw, NextBlock, Drawn, CardBlock, Plating;
        public bool KeepsBlock;
        // Value is every guess about the future; Unknown is the part the simulation in Lookahead.cs can't play out.
        public float Value, Unknown;
        public bool Drew, Gambit;
        public int[] Hp = null!, EBlock = null!, Poison = null!, Doom = null!, Artifact = null!, VulnAdded = null!, WeakAdded = null!, Slippery = null!, TurnCap = null!, CurlUp = null!;
        public float[] StrDown = null!, StrGone = null!;
        public bool[] Stunned = null!;
        public List<Orb> Orbs = null!;
        public float[] Engine = null!;
        public int DoomTarget = -1;
        public float Forged;

        public float Has(Lasting what) => Engine[(int)what];
        public State? Prev;
        public Playable? Card;
        public int Target = -1;
        public int Depth;
        public float Score;

        public State Next(Playable card, int target)
        {
            State s = (State)MemberwiseClone();
            s.Hp = (int[])Hp.Clone();
            s.EBlock = (int[])EBlock.Clone();
            s.Poison = (int[])Poison.Clone();
            s.Doom = (int[])Doom.Clone();
            s.Artifact = (int[])Artifact.Clone();
            s.VulnAdded = (int[])VulnAdded.Clone();
            s.WeakAdded = (int[])WeakAdded.Clone();
            s.Slippery = (int[])Slippery.Clone();
            s.TurnCap = (int[])TurnCap.Clone();
            s.CurlUp = (int[])CurlUp.Clone();
            s.StrDown = (float[])StrDown.Clone();
            s.StrGone = (float[])StrGone.Clone();
            s.Stunned = (bool[])Stunned.Clone();
            s.Orbs = new List<Orb>(Orbs);
            s.Engine = (float[])Engine.Clone();
            s.Prev = this;
            s.Card = card;
            s.Target = target;
            s.Depth = Depth + 1;
            return s;
        }

        // Two orders that reach the same position only need to be explored once.
        public int Fingerprint()
        {
            HashCode h = new();
            h.Add(Played); h.Add(Energy); h.Add(Stars); h.Add(Block); h.Add(HpLost); h.Add(Osty);
            h.Add(Strength); h.Add(Dexterity); h.Add(Vigor); h.Add(Orbs.Count); h.Add(MathF.Round(Value, 1));
            for (int i = 0; i < Hp.Length; i++)
            {
                h.Add(Hp[i]); h.Add(EBlock[i]); h.Add(Poison[i]); h.Add(Doom[i]); h.Add(VulnAdded[i]); h.Add(WeakAdded[i]); h.Add(StrDown[i]); h.Add(Slippery[i]); h.Add(CurlUp[i]);
            }
            return h.ToHashCode();
        }
    }

    // Best plan judging only this turn plus rules of thumb about the future.
    public static Plan SolveTurn(Snapshot snap)
    {
        (State root, State best, float turnsLeft) = Search(snap, BeamWidth, null);
        return Describe(snap, root, best, turnsLeft);
    }

    private static (State Root, State Best, float TurnsLeft) Search(Snapshot snap, int width, List<State>? all)
    {
        int n = snap.Enemies.Count;
        State root = new()
        {
            Energy = snap.Energy, Stars = snap.Stars, Block = snap.Block, Osty = snap.OstyHp,
            Intangible = snap.Intangible, Buffer = snap.Buffer, Vigor = snap.VigorBonus,
            Hp = snap.Enemies.Select(e => e.Hp).ToArray(),
            EBlock = snap.Enemies.Select(e => e.Block).ToArray(),
            Poison = snap.Enemies.Select(e => e.Poison).ToArray(),
            Doom = snap.Enemies.Select(e => e.Doom).ToArray(),
            Artifact = snap.Enemies.Select(e => e.Artifact).ToArray(),
            Slippery = snap.Enemies.Select(e => e.Slippery).ToArray(),
            TurnCap = snap.Enemies.Select(e => e.TurnCap).ToArray(),
            CurlUp = snap.Enemies.Select(e => e.CurlUp).ToArray(),
            VulnAdded = new int[n], WeakAdded = new int[n], StrDown = new float[n], StrGone = new float[n], Stunned = new bool[n],
            Orbs = new List<Orb>(snap.Orbs), Gambit = snap.Gambit, Engine = (float[])snap.Engine.Clone()
        };
        float turnsLeft = TurnsLeft(snap);
        root.Score = Evaluate(snap, root, turnsLeft, out _);
        State best = root;
        all?.Add(root);
        List<State> beam = new() { root };
        HashSet<int> seen = new() { root.Fingerprint() };
        for (int depth = 0; depth < MaxDepth && beam.Count > 0; depth++)
        {
            List<State> next = new();
            foreach (State s in beam)
            {
                if (AllDead(snap, s))
                {
                    continue;
                }
                HashSet<string> tried = new();
                for (int c = 0; c < snap.Cards.Count && c < 64; c++)
                {
                    Playable card = snap.Cards[c];
                    if ((s.Played & (1L << c)) != 0 || card.Drink != Drink.Calculated || !CanAfford(snap, card, s) || !tried.Add(card.Key))
                    {
                        continue;
                    }
                    if (card.NeedsTarget)
                    {
                        for (int t = 0; t < n; t++)
                        {
                            if (s.Hp[t] > 0 && snap.Enemies[t].Hittable)
                            {
                                Try(c, card, t);
                            }
                        }
                    }
                    else
                    {
                        Try(c, card, -1);
                    }
                }

                void Try(int index, Playable card, int target)
                {
                    State child = s.Next(card, target);
                    child.Played |= 1L << index;
                    Apply(snap, child, card, target, turnsLeft);
                    if (!seen.Add(child.Fingerprint()))
                    {
                        return;
                    }
                    child.Score = Evaluate(snap, child, turnsLeft, out _);
                    next.Add(child);
                    all?.Add(child);
                    // A card has to earn its place: ties go to the shorter plan.
                    if (child.Score > best.Score + 0.05f)
                    {
                        best = child;
                    }
                }
            }
            // Unspent energy is potential, so don't drop setup plays too early.
            beam = next.OrderByDescending(s => s.Score + 4f * Math.Min(s.Energy, 5)).Take(width).ToList();
        }
        return (root, best, turnsLeft);
    }

    private static bool CanAfford(Snapshot snap, Playable card, State s) =>
        s.Cards + snap.PlayedCards < snap.Charms.MostCards && !(card.OnlyFirstSkill && s.Skills > 0) && !(card.OnlyFirstCard && s.Cards > 0) && !(card.OnlyOneBound && s.Bound > 0) &&
        (card.CostsX ? s.Energy > 0 : CostNow(card, s) <= s.Energy) && card.StarCost <= s.Stars && (!card.NeedsOsty || s.Osty > 0);

    private static int CostNow(Playable card, State s) => card.Kind == CardKind.Skill && card.Cost < 90 && s.Has(Lasting.FreeSkills) > 0 ? 0 : card.Cost;

    private static float TurnsLeft(Snapshot snap)
    {
        float hp = snap.Enemies.Where(e => !e.Minion).Sum(e => Math.Max(0, e.Hp) + e.Block * 0.5f);
        return Math.Clamp(For(snap).Length * hp / (14f + 8f * snap.Act), 1f, For(snap).MostTurns);
    }

    private static bool AllDead(Snapshot snap, State s)
    {
        for (int i = 0; i < s.Hp.Length; i++)
        {
            if (s.Hp[i] > 0 ? !snap.Enemies[i].Minion : snap.Enemies[i].Returns)
            {
                return false;
            }
        }
        return s.Hp.Length > 0;
    }

    private static void Apply(Snapshot snap, State s, Playable card, int target, float turnsLeft)
    {
        int x = s.Energy, spent = card.CostsX ? x : CostNow(card, s), attacksBefore = s.Attacks;
        if (card.Kind != CardKind.Potion && spent >= 2)
        {
            GainBlock(snap, s, snap.Charms.HelmetBlock);
        }
        s.Energy -= card.CostsX ? s.Energy : CostNow(card, s);
        s.Stars -= card.StarCost;
        Guess(s, card.ExtraValue - card.PotionCost);
        bool usedVigor = false;
        int[] hpBefore = s.Hp;
        s.Hp = (int[])hpBefore.Clone();
        if (card.Id == "FranticEscape")
        {
            s.Escapes++;
        }

        int lostBefore = s.HpLost;
        float energyForPower = s.Has(Lasting.PowerEnergy), lightningForPower = s.Has(Lasting.PowerLightning), cardDoom = s.Has(Lasting.CardDoom);
        // Echo Form: the first cards of the turn count twice.
        IEnumerable<Effect> effects = card.Kind != CardKind.Potion && s.Cards + snap.PlayedCards < s.Has(Lasting.Echo) ? card.Effects.Concat(card.Effects) : card.Effects;
        foreach (Effect e in effects)
        {
            int hits = e.HitsAreX ? x : e.Hits;
            float amount = e.AmountIsX ? x * Math.Max(1, e.Amount) : e.Amount;
            switch (e.Kind)
            {
                case Fx.Damage:
                    if (card.Id == "Finisher")
                    {
                        hits += s.Attacks; // the snapshot already counts attacks played before it
                    }
                    DealDamage(snap, s, card, e, target, hits);
                    usedVigor |= e.Powered;
                    break;
                case Fx.Block:
                    for (int i = 0; i < hits; i++)
                    {
                        GainBlock(snap, s, card.Kind == CardKind.Potion ? amount : (amount + s.Dexterity + snap.DexterityBonus) * snap.BlockScale * FirstBlock(snap, s));
                    }
                    s.BlockCards += card.Kind == CardKind.Potion ? 0 : 1;
                    break;
                case Fx.HpLoss:
                    s.HpLost += (int)amount;
                    break;
                case Fx.Heal:
                    s.HpLost = Math.Max(s.HpLost - (int)amount, -(snap.MaxHp - snap.Hp));
                    break;
                case Fx.Energy:
                    s.Energy += (int)amount;
                    break;
                case Fx.Stars:
                    s.Stars += (int)amount;
                    Guess(s, amount * 1.5f);
                    break;
                case Fx.Draw:
                    if (!snap.CannotDraw)
                    {
                        // Unknown cards are worth more while there is energy left to play them.
                        int usable = Math.Min((int)amount, snap.HandSpace + s.Depth);
                        s.Value += Math.Min(usable, s.Energy) * 6f + Math.Max(0, usable - s.Energy) * 2f;
                        s.Drew |= usable > 0;
                        s.Drawn += Math.Max(0, usable);
                    }
                    break;
                case Fx.Summon:
                    s.Osty += (int)amount;
                    Guess(s, amount * 0.25f);
                    break;
                case Fx.Forge:
                    s.Forged += amount;
                    s.Value += amount * 0.7f;
                    break;
                case Fx.Shiv:
                    // Shivs cost 0, so treat them as played straight away.
                    Effect shiv = new() { Kind = Fx.Damage, Powered = true, Scope = Scope.Target, PerEnemy = snap.Enemies.Select(en => (snap.ShivDamage + s.Has(Lasting.ShivDamage)) * (en.MeasuredVulnerable ? 1.5f : 1f)).ToArray() };
                    for (int i = 0; i < (int)amount * hits; i++)
                    {
                        int t = WeakestAlive(snap, s);
                        if (t >= 0)
                        {
                            DealDamage(snap, s, card, shiv, t, 1);
                            s.Attacks++;
                            GainBlock(snap, s, snap.BlockPerCard + s.CardBlock + snap.BlockPerAttack);
                            Made(snap, s, 1);
                        }
                    }
                    break;
                case Fx.Orb:
                    for (int i = 0; i < hits; i++)
                    {
                        Channel(snap, s, e.Power);
                    }
                    break;
                case Fx.Evoke:
                    for (int i = 0; i < hits; i++)
                    {
                        EvokeFirst(snap, s, remove: i == hits - 1);
                    }
                    break;
                case Fx.Stun:
                    if (target >= 0)
                    {
                        s.Stunned[target] = true;
                    }
                    break;
                case Fx.Power:
                    ApplyPower(snap, s, e, target, amount, turnsLeft);
                    break;
            }
        }

        for (int t = 0; t < s.Hp.Length; t++)
        {
            if (snap.Enemies[t].Explosive > 0 && hpBefore[t] > 0 && s.Hp[t] <= 0)
            {
                int blocked = Math.Min(s.Block, snap.Enemies[t].Explosive);
                s.Block -= blocked;
                s.HpLost += snap.Enemies[t].Explosive - blocked;
            }
        }
        if (card.Kind != CardKind.Potion)
        {
            if (usedVigor)
            {
                s.Vigor = 0;
            }
            s.Cards++;
            s.Bound += card.OnlyOneBound ? 1 : 0;
            if (card.Kind == CardKind.Skill)
            {
                s.Skills++;
            }
            for (int t = 0; t < s.Hp.Length; t++)
            {
                Enemy enemy = snap.Enemies[t];
                if (s.Hp[t] <= 0)
                {
                    continue;
                }
                if (s.CurlUp[t] > 0 && card.Kind == CardKind.Attack && s.Hp[t] < hpBefore[t])
                {
                    s.EBlock[t] += s.CurlUp[t];
                    s.CurlUp[t] = 0;
                }
                if (enemy.Enrage > 0 && card.Kind == CardKind.Skill)
                {
                    s.StrDown[t] -= enemy.Enrage;
                    s.StrGone[t] -= enemy.Enrage;
                    s.Value -= enemy.Enrage * Math.Max(0, turnsLeft - 1) * EnrageWeight;
                }
            }
            GainBlock(snap, s, snap.BlockPerCard + s.CardBlock);
            if (card.Kind == CardKind.Attack)
            {
                s.Attacks++;
                GainBlock(snap, s, snap.BlockPerAttack);
            }
            s.Powers += card.Kind == CardKind.Power ? 1 : 0;
            UseCharms(snap, s, card, attacksBefore, hpBefore);
            Made(snap, s, card.Makes);
            GainBlock(snap, s, card.StarCost * s.Has(Lasting.StarBlock));
            if (card.Exhausts || card.Kind == CardKind.Skill && s.Has(Lasting.FreeSkills) > 0)
            {
                GainBlock(snap, s, snap.BlockPerExhaust + s.Has(Lasting.ExhaustBlock));
                if (s.Has(Lasting.ExhaustDraw) is > 0 and var draw && !snap.CannotDraw)
                {
                    s.Drawn += (int)draw;
                    s.Drew = true;
                    s.Value += draw * (s.Energy > 0 ? 5f : 2f);
                }
            }
            if (card.Kind == CardKind.Power)
            {
                s.Energy += (int)energyForPower;
                for (int i = 0; i < (int)lightningForPower; i++)
                {
                    Channel(snap, s, "LightningOrb");
                }
            }
            if (s.HpLost > lostBefore)
            {
                s.Strength += s.Has(Lasting.HurtStrength);
                s.Value += s.Has(Lasting.HurtStrength) * Math.Max(0, turnsLeft - 1) * 2.2f;
                HurtAll(snap, s, s.Has(Lasting.HurtDamage));
            }
            if (cardDoom > 0 && s.DoomTarget >= 0 && s.Hp[s.DoomTarget] > 0)
            {
                s.Doom[s.DoomTarget] += (int)cardDoom;
                GainBlock(snap, s, s.Has(Lasting.DoomBlock));
            }
        }
    }

    private static void GainBlock(Snapshot snap, State s, float amount)
    {
        if (amount > 0 && !snap.CannotBlock)
        {
            s.Block += (int)amount;
            if (s.Has(Lasting.BlockDamage) is > 0 and var damage && WeakestAlive(snap, s) is >= 0 and int t)
            {
                Hurt(snap, s, t, (int)damage, false);
            }
        }
    }

    private static void HurtAll(Snapshot snap, State s, float damage)
    {
        for (int t = 0; damage > 0 && t < s.Hp.Length; t++)
        {
            if (s.Hp[t] > 0 && snap.Enemies[t].Hittable)
            {
                Hurt(snap, s, t, (int)damage, false);
            }
        }
    }

    // Relics that make the first Block card count double. The numbers on the cards may include it.
    private static float FirstBlock(Snapshot snap, State s)
    {
        Charms c = snap.Charms;
        if (!c.Vambrace && !c.Legion)
        {
            return 1f;
        }
        bool twice = s.BlockCards == 0 && (c.Vambrace && !snap.Count.VambraceUsed || c.Legion && snap.Count.LegionIn <= 0);
        return (twice ? 2f : 1f) / (c.BlockMeasured ? 2f : 1f);
    }

    // What relics do after a card was played.
    private static void UseCharms(Snapshot snap, State s, Playable card, int attacksBefore, int[] hpBefore)
    {
        Charms c = snap.Charms;
        Charms.Counters n = snap.Count;
        int attacks = s.Attacks - attacksBefore;
        GainBlock(snap, s, attacks * c.AttackBlock);
        for (int i = n.Attacks + attacksBefore + 1; i <= n.Attacks + s.Attacks; i++)
        {
            if (i % 3 == 0)
            {
                GainBlock(snap, s, c.FanBlock);
                s.Strength += c.Shuriken;
                s.Dexterity += c.Kunai;
                if (c.KusarigamaDamage > 0 && WeakestAlive(snap, s) is >= 0 and int t)
                {
                    Hurt(snap, s, t, c.KusarigamaDamage, false);
                }
            }
        }
        s.Energy += c.NunchakuEnergy * Crossed(n.AttackTally + attacksBefore, attacks, 10);
        if (card.Kind == CardKind.Skill)
        {
            if ((n.Skills + s.Skills) % 3 == 0)
            {
                HurtAll(snap, s, c.OpenerDamage);
            }
            GainBlock(snap, s, c.ForkBlock * Crossed(n.SkillTally + s.Skills - 1, 1, 10));
        }
        if (card.Kind == CardKind.Power)
        {
            GainBlock(snap, s, n.PowersEver == 0 && s.Powers == 1 ? c.FirstPowerBlock : 0);
            HurtAll(snap, s, c.PowerDamage);
            DrawMore(snap, s, c.PowerDraw);
            s.Energy += c.PowerEnergy;
        }
        DrawMore(snap, s, c.ClubDraw * Crossed(n.CardTally + s.Cards - 1, 1, 4));
        if (c.ExhaustDamage > 0 && card.Exhausts && WeakestAlive(snap, s) is >= 0 and int foe)
        {
            Hurt(snap, s, foe, c.ExhaustDamage, false);
        }
        if (c.KillEnergy > 0)
        {
            int kills = s.Hp.Where((hp, i) => hp <= 0 && hpBefore[i] > 0).Count();
            s.Energy += kills * c.KillEnergy;
            DrawMore(snap, s, kills * c.KillDraw);
        }
        if (c.Rainbow && s.Rainbows + n.Rainbows == 0 && n.Attacks + s.Attacks > 0 && n.Skills + s.Skills > 0 && n.Powers + s.Powers > 0)
        {
            s.Rainbows++;
            s.Strength++;
            s.Dexterity++;
        }
    }

    private static int Crossed(int before, int more, int every) => (before + more) / every - before / every;

    private static void DrawMore(Snapshot snap, State s, int cards)
    {
        if (cards > 0 && !snap.CannotDraw)
        {
            s.Drawn += cards;
            s.Drew = true;
            s.Value += cards * (s.Energy > 0 ? 5f : 2f);
        }
    }

    // Cards created during the fight.
    private static void Made(Snapshot snap, State s, int count)
    {
        for (int i = 0; i < count; i++)
        {
            s.Strength += s.Has(Lasting.MakeStrength);
            GainBlock(snap, s, s.Has(Lasting.MakeBlock));
        }
    }

    private static int WeakestAlive(Snapshot snap, State s)
    {
        int best = -1;
        for (int i = 0; i < s.Hp.Length; i++)
        {
            if (s.Hp[i] > 0 && snap.Enemies[i].Hittable && (best < 0 || s.Hp[i] + s.EBlock[i] < s.Hp[best] + s.EBlock[best]))
            {
                best = i;
            }
        }
        return best;
    }

    private static void DealDamage(Snapshot snap, State s, Playable card, Effect e, int target, int hits)
    {
        if (e.Scope == Scope.RandomEnemy)
        {
            // Spread expected damage evenly. Never counts on a lucky target for a kill.
            int alive = s.Hp.Count(h => h > 0);
            if (alive == 0)
            {
                return;
            }
            for (int t = 0; t < s.Hp.Length; t++)
            {
                if (s.Hp[t] > 0)
                {
                    int total = (int)(HitAmount(snap, s, card, e, t) * hits / alive);
                    Hurt(snap, s, t, alive == 1 ? total : Math.Min(total, s.Hp[t] + s.EBlock[t] - 1), e.Unblockable);
                }
            }
            return;
        }
        for (int t = 0; t < s.Hp.Length; t++)
        {
            if (s.Hp[t] <= 0 || (e.Scope == Scope.Target && t != target) || !snap.Enemies[t].Hittable)
            {
                continue;
            }
            // Dismantle only repeats on a Vulnerable target, Spite only after you lost HP this turn.
            int times = card.Id == "Dismantle" && snap.Enemies[t].Vulnerable + s.VulnAdded[t] <= 0 || card.Id == "Spite" && !card.Boosted && s.HpLost <= 0 ? 1 : hits;
            for (int h = 0; h < times && s.Hp[t] > 0; h++)
            {
                int before = s.Hp[t];
                Hurt(snap, s, t, (int)HitAmount(snap, s, card, e, t), e.Unblockable);
                if (e.Powered && s.Hp[t] < before)
                {
                    s.Poison[t] += (int)s.Has(Lasting.HitPoison);
                    s.Doom[t] += (int)((before - s.Hp[t]) * s.Has(Lasting.DamageDoom));
                }
                if (e.Powered && !card.NeedsOsty)
                {
                    int blocked = Math.Min(s.Block, snap.Enemies[t].Thorns);
                    s.Block -= blocked;
                    s.HpLost += snap.Enemies[t].Thorns - blocked;
                    Guess(s, -snap.Enemies[t].JunkPerHit * 1.5f);
                }
            }
        }
    }

    private static float HitAmount(Snapshot snap, State s, Playable card, Effect e, int t)
    {
        float damage = e.PerEnemy != null && t < e.PerEnemy.Length ? e.PerEnemy[t] : e.Amount;
        if (!e.Powered)
        {
            return damage;
        }
        // The game's number already covers the current position; add only what this plan changed.
        float bonus = s.Strength + s.Vigor + snap.StrengthBonus;
        if (card.Id == "BodySlam")
        {
            bonus += s.Block - snap.Block;
        }
        if (card.Id is "Unleash" or "Protector")
        {
            bonus += s.Osty - card.OstyRead; // damage grows with Osty
        }
        if (card.Id == "SovereignBlade")
        {
            bonus += s.Forged + snap.Forged;
        }
        bool measured = snap.Enemies[t].MeasuredVulnerable;
        bool vulnerable = snap.Enemies[t].Vulnerable + s.VulnAdded[t] > 0;
        damage += bonus * (measured ? 1.5f : 1f) * (snap.Weak ? 0.75f : 1f);
        damage *= vulnerable == measured ? 1f : vulnerable ? 1.5f : 1 / 1.5f;
        if (snap.Charms.PenNib)
        {
            // Attacks is raised after the card was played, so this is the attack being played now.
            bool twice = (snap.Count.NibTally + s.Attacks) % 10 == 9;
            damage *= (twice ? 2f : 1f) / (snap.Charms.NibMeasured ? 2f : 1f);
        }
        return Math.Max(0, damage * snap.DealScale);
    }

    private static void Hurt(Snapshot snap, State s, int t, int damage, bool unblockable)
    {
        if (!unblockable)
        {
            int blocked = Math.Min(s.EBlock[t], damage);
            s.EBlock[t] -= blocked;
            damage -= blocked;
        }
        if (damage <= 0)
        {
            return;
        }
        if (snap.Enemies[t].HitCap > 0)
        {
            damage = Math.Min(damage, snap.Enemies[t].HitCap);
        }
        if (snap.Enemies[t].Intangible > 0)
        {
            damage = Math.Min(damage, 1);
        }
        if (s.Slippery[t] > 0)
        {
            damage = 1;
            s.Slippery[t]--;
            s.Value += 4f;
        }
        if (s.TurnCap[t] >= 0)
        {
            damage = Math.Min(damage, s.TurnCap[t]);
            s.TurnCap[t] -= damage;
        }
        s.Hp[t] = Math.Max(0, s.Hp[t] - damage);
    }

    private static void Channel(Snapshot snap, State s, string type)
    {
        int slots = snap.OrbSlots + (int)s.Has(Lasting.OrbSlots);
        if (slots <= 0)
        {
            return;
        }
        if (s.Orbs.Count >= slots)
        {
            EvokeFirst(snap, s, remove: true);
        }
        Orb? same = snap.Orbs.FirstOrDefault(o => o.Type == type);
        s.Orbs.Add(same != null && type != "DarkOrb" ? same : type switch
        {
            "LightningOrb" => new Orb { Type = type, Passive = 3, Evoke = 8 },
            "FrostOrb" => new Orb { Type = type, Passive = 2, Evoke = 5 },
            "DarkOrb" => new Orb { Type = type, Passive = 6, Evoke = 6 },
            "PlasmaOrb" => new Orb { Type = type, Passive = 1, Evoke = 2 },
            _ => new Orb { Type = type, Passive = 3, Evoke = 5 }
        });
    }

    private static void EvokeFirst(Snapshot snap, State s, bool remove)
    {
        if (s.Orbs.Count == 0)
        {
            return;
        }
        Orb orb = s.Orbs[0];
        float focus = s.Has(Lasting.Focus) - snap.Engine[(int)Lasting.Focus];
        if (remove)
        {
            s.Orbs.RemoveAt(0);
        }
        switch (orb.Type)
        {
            case "FrostOrb":
                GainBlock(snap, s, orb.Evoke + focus);
                break;
            case "PlasmaOrb":
                s.Energy += (int)orb.Evoke;
                break;
            default:
                int t = orb.Type == "DarkOrb" || s.Hp.Count(h => h > 0) == 1 ? WeakestAlive(snap, s) : -1;
                if (t >= 0)
                {
                    Hurt(snap, s, t, (int)(orb.Evoke + (orb.Type == "DarkOrb" ? 0 : focus)), false);
                }
                else
                {
                    s.Value += (orb.Evoke + focus) * 0.6f;
                }
                if (orb.Type == "LightningOrb")
                {
                    int struck = WeakestAlive(snap, s);
                    if (struck >= 0 && s.Has(Lasting.LightningDamage) > 0)
                    {
                        Hurt(snap, s, struck, (int)s.Has(Lasting.LightningDamage), false);
                    }
                }
                break;
        }
    }

    // Strength loss that only lasts this turn.
    private static readonly HashSet<string> TemporaryStrengthLoss = new()
    {
        "PiercingWailPower", "DarkShacklesPower", "EnfeeblingTouchPower", "ManglePower", "ShacklingPotionPower", "CrushUnderPower", "DyingStarPower"
    };

    private static void ApplyPower(Snapshot snap, State s, Effect e, int target, float amount, float turnsLeft)
    {
        if (e.Scope == Scope.Self)
        {
            ApplySelfPower(snap, s, e.Power, amount, turnsLeft);
            return;
        }
        for (int t = 0; t < s.Hp.Length; t++)
        {
            if (s.Hp[t] <= 0 || (e.Scope == Scope.Target && t != target))
            {
                continue;
            }
            if (e.Needs == "Poison" && s.Poison[t] <= 0 || e.Needs == "Vulnerable" && snap.Enemies[t].Vulnerable + s.VulnAdded[t] <= 0 || e.Needs == "Attack" && snap.Enemies[t].HitCount <= 0)
            {
                continue;
            }
            if (e.Needs == "Vulnerable")
            {
                amount = snap.Enemies[t].Vulnerable + s.VulnAdded[t]; // doubles it
            }
            if (s.Artifact[t] > 0)
            {
                s.Artifact[t]--;
                s.Value += 1.5f;
                continue;
            }
            if (s.Has(Lasting.DebuffDamage) > 0)
            {
                Hurt(snap, s, t, (int)s.Has(Lasting.DebuffDamage), false);
            }
            if (e.Power == "OblivionPower")
            {
                s.Engine[(int)Lasting.CardDoom] += amount;
                s.DoomTarget = t;
                s.Value += s.Energy * 1.5f;
                continue;
            }
            Enemy enemy = snap.Enemies[t];
            float share = e.Scope == Scope.RandomEnemy ? 1f / Math.Max(1, s.Hp.Count(h => h > 0)) : 1f;
            float futureTurns = Math.Max(0, turnsLeft - 1);
            switch (e.Power)
            {
                case "VulnerablePower":
                    s.Value += Math.Min(Math.Max(0, enemy.Vulnerable + s.VulnAdded[t] + amount - 1), futureTurns) * 4f
                        - Math.Min(Math.Max(0, enemy.Vulnerable + s.VulnAdded[t] - 1), futureTurns) * 4f;
                    s.VulnAdded[t] += (int)amount;
                    break;
                case "WeakPower":
                    s.Value += Math.Min(amount, futureTurns) * 2f;
                    s.WeakAdded[t] += (int)amount;
                    break;
                case "PoisonPower":
                    s.Poison[t] += (int)(amount * Math.Max(1, e.Hits) * share);
                    break;
                case "DoomPower":
                    s.Doom[t] += (int)(amount * share);
                    GainBlock(snap, s, s.Has(Lasting.DoomBlock));
                    break;
                case "StrengthPower":
                    s.StrDown[t] -= amount;
                    s.StrGone[t] -= amount;
                    s.Value -= amount * futureTurns * 1.1f;
                    break;
                default:
                    if (TemporaryStrengthLoss.Contains(e.Power))
                    {
                        s.StrDown[t] += Math.Abs(amount);
                    }
                    else
                    {
                        Guess(s, 3f);
                    }
                    break;
            }
        }
    }

    private static void ApplySelfPower(Snapshot snap, State s, string power, float amount, float turnsLeft)
    {
        float future = Math.Max(0, turnsLeft - 1);
        if (Engine.Knows(power))
        {
            s.Value += Engine.Add(s.Engine, power, amount, future);
            return;
        }
        switch (power)
        {
            case "TheGambitPower":
                s.Gambit = true;
                s.Value -= 25f * Math.Min(future, 4); // every later attack has to be fully blocked too
                break;
            case "StrengthPower":
                s.Strength += amount;
                s.Value += amount * future * 2.2f;
                break;
            case "DexterityPower":
                s.Dexterity += amount;
                s.Value += amount * future * 1.6f;
                break;
            case "SetupStrikePower" or "FlexPotionPower":
                s.Strength += amount;
                s.PassingStrength += amount;
                break;
            case "AnticipatePower" or "SpeedPotionPower":
                s.Dexterity += amount;
                s.PassingDexterity += amount;
                break;
            case "VigorPower" or "AimPower":
                s.Vigor += amount;
                s.Value += amount * 0.3f;
                break;
            case "IntangiblePower":
                s.Intangible += (int)amount;
                s.Value += Math.Min(amount - 1, future) * 12f;
                break;
            case "BufferPower":
                s.Buffer += (int)amount;
                s.Value += amount * 4f;
                break;
            case "PlatingPower":
                s.Plating += (int)amount;
                s.Value += amount * Math.Min(future, amount) * 0.6f;
                break;
            case "NoxiousFumesPower":
                s.PoisonPerTurn += amount;
                s.Value += amount * future * 1.6f * s.Hp.Count(h => h > 0);
                break;
            case "AfterimagePower":
                s.CardBlock += (int)amount;
                s.Value += amount * future * 3f;
                break;
            case "BarricadePower" or "BlurPower":
                s.KeepsBlock = true;
                s.Value += 2f + future;
                break;
            case "InfiniteBladesPower":
                s.DamagePerTurn += amount * snap.ShivDamage;
                s.Value += amount * future * 2.5f;
                break;
            case "DemonFormPower":
                s.StrengthPerTurn += amount;
                s.Value += amount * future * (future + 1) * 1.1f;
                break;
            case "EnergyNextTurnPower":
                s.NextEnergy += (int)amount;
                s.Value += amount * (future > 0 ? 5f : 0f);
                break;
            case "DrawCardsNextTurnPower":
                s.NextDraw += (int)amount;
                s.Value += amount * (future > 0 ? 3f : 0f);
                break;
            case "BlockNextTurnPower" or "StretchPower":
                s.NextBlock += (int)amount;
                s.Value += amount * (future > 0 ? 0.6f : 0f);
                break;
            case "ThornsPower" or "FlameBarrierPower":
                Guess(s, amount * snap.Enemies.Where((en, i) => s.Hp[i] > 0).Sum(en => en.HitCount) * 0.7f);
                break;
            case "RagePower":
                // Later attacks this turn each give Block; approximate with energy left.
                s.Value += amount * Math.Min(s.Energy, 3) * 0.7f;
                break;
            case "NoDrawPower" or "NoBlockPower" or "BiasedCognitionPower" or "WraithFormPower" or "HyperbeamFocusDownPower":
                Guess(s, -future);
                break;
            default:
                // An unlisted buff: worth more the longer the fight still goes on.
                Guess(s, 2f + 2.2f * Math.Min(future, 5));
                break;
        }
    }

    private static void Guess(State s, float value)
    {
        s.Value += value;
        s.Unknown += value;
    }

    private struct Outcome
    {
        public int OstyLeft, BufferLeft;
        public int HpLoss, Incoming, Block;
        public bool Win, Deadly;
    }

    private static float Evaluate(Snapshot snap, State s, float turnsLeft, out Outcome o)
    {
        o = default;
        Weights w = For(snap);
        float score = s.Value * w.Future;
        int block = s.Block + (snap.CannotBlock ? 0 : snap.EndTurnBlock + s.Plating);
        int endDamage = snap.EndTurnDamage;
        bool[] dead = new bool[s.Hp.Length];
        Charms charms = snap.Charms;
        if (!snap.CannotBlock)
        {
            block += s.Block == 0 ? charms.NoBlockBlock : 0;
            block += snap.Count.Attacks + s.Attacks == 0 ? charms.NoAttackBlock : 0;
            if (charms.HandBlock > 0)
            {
                block += charms.HandBlock * Math.Max(0, snap.Cards.Count(c => c.Kind != CardKind.Potion) - s.Cards + s.Drawn);
            }
            if (charms.FirstOrbTwice && s.Orbs.Count > 0 && s.Orbs[0].Type == "FrostOrb")
            {
                block += (int)(s.Orbs[0].Passive + s.Has(Lasting.Focus) - snap.Engine[(int)Lasting.Focus]);
            }
        }
        foreach (Orb orb in s.Orbs)
        {
            switch (orb.Type)
            {
                case "FrostOrb": block += (int)(orb.Passive + s.Has(Lasting.Focus) - snap.Engine[(int)Lasting.Focus]); score += orb.Passive * 0.5f * Math.Min(turnsLeft, 4); break;
                case "LightningOrb": score += orb.Passive * 0.5f * Math.Min(turnsLeft, 4); break;
                case "PlasmaOrb": score += 5f * Math.Min(turnsLeft - 1, 3); break;
                default: score += orb.Passive * 0.4f * Math.Min(turnsLeft, 4); break;
            }
        }
        o.Win = AllDead(snap, s);

        int hpLoss = s.HpLost;
        int osty = s.Osty;
        int buffer = s.Buffer;
        if (!o.Win)
        {
            hpLoss += snap.EndTurnHpLoss;
            for (int c = 0; c < snap.Cards.Count && c < 64; c++)
            {
                if ((s.Played & (1L << c)) == 0)
                {
                    endDamage += snap.Cards[c].HeldDamage;
                    hpLoss += snap.Cards[c].HeldHpLoss;
                }
            }
            TakeHit(endDamage);
            if (snap.Sandpit > 0)
            {
                // At 0 you are eaten, whatever your HP and Block.
                int left = snap.Sandpit - 1 + s.Escapes;
                score -= left <= 0 ? 900f : left == 1 ? 70f : left == 2 ? 36f : left == 3 ? 16f : left == 4 ? 6f : 0f;
                o.Deadly = left <= 0;
            }
        }
        for (int i = 0; i < s.Hp.Length; i++)
        {
            Enemy e = snap.Enemies[i];
            float threat = Math.Max(e.HitDamage * e.HitCount, e.Minion ? 4f : 5f + 3f * snap.Act) + e.Growth * 2.5f;
            // Poison ticks before the enemy acts, so it can stop the attack.
            bool poisonKills = s.Hp[i] > 0 && s.Poison[i] >= s.Hp[i];
            dead[i] = s.Hp[i] <= 0 || o.Win || poisonKills;
            if (!dead[i] && !s.Stunned[i])
            {
                float hit = e.HitDamage - s.StrDown[i];
                if (e.Weak == 0 && s.WeakAdded[i] > 0)
                {
                    hit *= 0.75f;
                }
                int perHit = Math.Max(0, (int)hit);
                if (s.Has(Lasting.Shelter) > 0 && e.Vulnerable + s.VulnAdded[i] > 0)
                {
                    perHit -= snap.Engine[(int)Lasting.Shelter] > 0 && e.Vulnerable > 0 ? 0 : perHit / 2;
                }
                if (s.Intangible > 0)
                {
                    perHit = Math.Min(perHit, 1);
                }
                int before = hpLoss;
                for (int h = 0; h < e.HitCount; h++)
                {
                    o.Incoming += perHit;
                    TakeHit(perHit);
                }
                if (s.Gambit && hpLoss > before && !o.Deadly)
                {
                    score -= 900f;
                    o.Deadly = true;
                }
            }
            // Doom kills at the end of the enemy turn, after it attacks.
            bool doomKills = !dead[i] && s.Doom[i] >= s.Hp[i];
            float weight = e.Bomb ? 0f : w.Damage + w.Threat * Math.Clamp(threat / Math.Max(12f, e.MaxHp), 0f, 1f);
            if (e.Minion)
            {
                weight *= 0.6f;
            }
            int removed = e.Hp - s.Hp[i];
            score += removed * weight + (e.Block - s.EBlock[i]) * 0.15f;
            if (dead[i] || doomKills)
            {
                score += (3f + threat * w.Kill * Math.Min(turnsLeft, 3f)) * (e.Minion ? 0.5f : 1f);
                score += s.Hp[i] * weight * 0.9f;
            }
            else
            {
                float poison = s.Poison[i];
                float ticks = Math.Min(poison, turnsLeft + 1);
                float poisonDamage = Math.Min(s.Hp[i], ticks * poison - ticks * (ticks - 1) / 2);
                score += poisonDamage * weight * 0.85f;
                score += Math.Min(s.Doom[i], s.Hp[i]) * weight * 0.7f;
            }
        }
        o.Block = block;
        o.HpLoss = hpLoss;
        o.OstyLeft = osty;
        o.BufferLeft = buffer;

        float healthy = Math.Clamp((float)(snap.Hp - Math.Max(0, hpLoss)) / Math.Max(1, snap.MaxHp), 0f, 1f);
        score -= hpLoss * (w.Hp + w.LowHp * (1f - healthy));
        // Osty stays: his HP soaks later hits and powers Unleash, so it is worth about half your own.
        score += Math.Min(osty, 30) * w.Hp * OstyWorth * (turnsLeft >= 1 ? 1f : 0f);
        if (hpLoss >= snap.Hp)
        {
            score -= 600f + (hpLoss - snap.Hp) * 3f;
        }
        if (o.Win)
        {
            score += 120f;
        }
        else if (snap.KeepsBlock || s.KeepsBlock)
        {
            score += Math.Max(0, block - o.Incoming) * 0.5f;
        }
        return score;

        void TakeHit(int damage)
        {
            if (damage <= 0)
            {
                return;
            }
            int blocked = Math.Min(block, damage);
            block -= blocked;
            damage -= blocked;
            if (damage <= 0)
            {
                return;
            }
            if (buffer > 0)
            {
                buffer--;
                return;
            }
            int absorbed = Math.Min(osty, damage);
            osty -= absorbed;
            hpLoss += Math.Min(Math.Max(0, damage - absorbed - charms.LessLoss), Math.Max(0, charms.MostLoss - hpLoss));
        }
    }

    public static float OstyWorth = 0.5f;

    // What a Skill played into Enrage costs, per Strength and turn left.
    public static float EnrageWeight = 1.5f;

    private static Plan Describe(Snapshot snap, State root, State best, float turnsLeft)
    {
        Plan plan = new() { Score = best.Score, BaselineScore = root.Score };
        for (State? s = best; s?.Card != null; s = s.Prev)
        {
            plan.Steps.Insert(0, new Step { Card = s.Card, Target = s.Target });
        }
        Evaluate(snap, root, turnsLeft, out Outcome nothing);
        Evaluate(snap, best, turnsLeft, out Outcome o);
        plan.HpLossIfNothing = nothing.HpLoss;
        plan.Incoming = o.Incoming;
        plan.HpLoss = o.HpLoss;
        plan.BlockAtEnd = best.Block + snap.EndTurnBlock + best.Plating;
        plan.Lethal = o.Win;
        plan.Dies = o.HpLoss >= snap.Hp || o.Deadly;
        plan.DrawsCards = best.Drew;
        for (int i = 0; i < snap.Enemies.Count; i++)
        {
            plan.DamageDealt += snap.Enemies[i].Hp - best.Hp[i];
            if (best.Hp[i] <= 0)
            {
                plan.Kills.Add(snap.Enemies[i].Name);
            }
        }
        return plan;
    }
}
