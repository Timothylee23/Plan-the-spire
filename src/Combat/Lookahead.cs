using System.Diagnostics;

namespace SpireCoach.Combat;

// Looks past this turn: takes the most promising plays, then plays out the rest of the fight
// many times with randomly drawn hands against the enemies' known patterns, and recommends the
// play that ends best on average.
public static partial class Planner
{
    private const int Horizon = 10, BossHorizon = 14;
    private const int QuickBeam = 12;

    public static int FirstRounds = 30, FinalRounds = 160, TimeLimitMs = 900;
    public static bool LookAhead = true;

    public static Plan Solve(Snapshot snap)
    {
        Plan plan = SolveCards(snap);
        if (PotionFirst(snap, plan) is { } potion)
        {
            // Whatever it gives can change the whole turn, so it goes first.
            plan.Steps.Insert(0, potion);
        }
        return plan;
    }

    private static Step? PotionFirst(Snapshot snap, Plan plan)
    {
        bool trouble = plan.Dies || plan.HpLoss >= snap.MaxHp * 0.1f;
        bool hurting = plan.HpLoss >= 4 || snap.Hp < snap.MaxHp * 0.6f;
        Playable? potion = plan.Lethal ? null : snap.Cards.Where(c => c.Drink switch
        {
            Drink.Always => true,
            Drink.Early => trouble || snap.Boss || (snap.Elite || snap.PotionsFull) && hurting,
            Drink.Trouble => trouble,
            _ => false
        }).MinBy(c => (c.Drink, c.Slot));
        if (potion == null)
        {
            return null;
        }
        int target = potion.NeedsTarget ? Enumerable.Range(0, snap.Enemies.Count).MaxBy(i => snap.Enemies[i].Hp) : -1;
        return new Step { Card = potion, Target = target };
    }

    private static Plan SolveCards(Snapshot snap)
    {
        if (!LookAhead || snap.Enemies.All(e => e.Moves.Count == 0))
        {
            return SolveTurn(snap);
        }
        (State root, State best, float turnsLeft) = Choose(snap);
        return Describe(snap, root, best, turnsLeft);
    }

    private static (State Root, State Best, float TurnsLeft) Choose(Snapshot snap)
    {
        List<State> all = new();
        (State root, State best, float turnsLeft) = Search(snap, BeamWidth, all);
        Evaluate(snap, best, turnsLeft, out Outcome quick);
        if (quick.Win && quick.HpLoss <= 0 && !UsesPotion(best))
        {
            return (root, best, turnsLeft);
        }
        List<State> candidates = Candidates(snap, all, best, turnsLeft);
        if (candidates.Count > 1)
        {
            Stopwatch clock = Stopwatch.StartNew();
            float[] total = new float[candidates.Count];
            int[] runs = new int[candidates.Count];
            PlayOut(Enumerable.Range(0, candidates.Count).ToList(), 0, FirstRounds);
            List<int> finalists = Enumerable.Range(0, candidates.Count).OrderByDescending(Mean).Take(4).ToList();
            PlayOut(finalists, FirstRounds, FinalRounds);
            best = candidates[finalists.OrderByDescending(Mean).First()];

            float Mean(int i) => runs[i] == 0 ? float.MinValue : total[i] / runs[i];

            void PlayOut(List<int> which, int from, int to)
            {
                // Every candidate faces the same shuffles, so luck cancels out of the comparison.
                for (int round = from; round < to && (round == 0 || clock.ElapsedMilliseconds < TimeLimitMs); round++)
                {
                    int seed = round * 7919 + 17;
                    Parallel.ForEach(which, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 4, 1, 4) }, i =>
                    {
                        total[i] += candidates[i].Unknown + Simulate(snap, candidates[i], turnsLeft, new Piles(snap.DrawPile, snap.DiscardPile, seed), new Random(seed), snap.Boss ? BossHorizon : Horizon);
                        runs[i]++;
                    });
                }
            }
        }
        return (root, best, turnsLeft);
    }

    private static bool UsesPotion(State? s)
    {
        for (; s?.Card != null; s = s.Prev)
        {
            if (s.Card.Kind == CardKind.Potion)
            {
                return true;
            }
        }
        return false;
    }

    // The best few by rule of thumb, plus the safest and the most aggressive ones.
    private static List<State> Candidates(Snapshot snap, List<State> all, State best, float turnsLeft)
    {
        List<(State State, Outcome Out, int Damage)> rated = all.OrderByDescending(s => s.Score).Take(400).Select(s =>
        {
            Evaluate(snap, s, turnsLeft, out Outcome o);
            return (s, o, snap.Enemies.Select((e, i) => e.Hp - s.Hp[i]).Sum());
        }).ToList();
        List<State> picked = new() { best };
        HashSet<(int, int, int, int, int)> kinds = new();
        void Add(IEnumerable<(State State, Outcome Out, int Damage)> from, int count)
        {
            foreach ((State s, Outcome o, int damage) in from)
            {
                if (count == 0)
                {
                    return;
                }
                // Skip plays that come to the same thing.
                if (!picked.Contains(s) && kinds.Add((o.HpLoss, damage, s.Energy, s.Drawn, (int)s.Value)))
                {
                    picked.Add(s);
                    count--;
                }
            }
        }
        Add(rated, 7);
        Add(rated.OrderBy(r => r.Out.HpLoss).ThenByDescending(r => r.State.Score), 2);
        Add(rated.OrderByDescending(r => r.Damage).ThenByDescending(r => r.State.Score), 2);
        return picked;
    }

    // Plays the fight on from the given end of turn. Higher is better; 0 is a win without losing HP.
    private static float Simulate(Snapshot start, State state, float turnsLeft, Piles piles, Random random, int horizon = Horizon, bool carefully = false)
    {
        // Carefully: every turn is chosen the way the coach does it. Only for tools/Arena, since it takes long.
        (State, State, float) Play(Snapshot turn) => carefully ? Choose(piles.ShownOn(turn)) : Search(turn, QuickBeam, null);

        Snapshot now = start;
        float cost = 0;
        float price = start.Boss ? 0.4f : 1f; // you heal up after a boss
        int startHp = Math.Max(1, start.Enemies.Where(e => !e.Minion && !e.Bomb).Sum(e => e.Hp));
        for (int turn = 0; turn < horizon; turn++)
        {
            int before = now.Hp;
            // Drawing cards in the middle of the turn: draw them for real and keep playing.
            for (int again = 0; again < 3 && state.Drawn > 0; again++)
            {
                now = After(now, state, piles);
                int drawn = state.Drawn;
                now.Cards = now.Cards.Where(c => c.Kind != CardKind.Potion).ToList();
                piles.Draw(now.Cards, drawn);
                (_, state, turnsLeft) = Play(now);
            }
            Evaluate(now, state, turnsLeft, out Outcome o);
            int hp = now.Hp - o.HpLoss;
            cost += Math.Max(before - hp, 0) * price * (1f + (1f - Math.Clamp((float)hp / now.MaxHp, 0f, 1f)));
            if (hp <= 0 || o.Deadly || now.Doom >= hp)
            {
                float left = now.Enemies.Select((e, i) => e.Minion || e.Bomb ? 0 : Math.Max(0, state.Hp[i])).Sum() / (float)startHp;
                // Not counting the HP lost: having less to lose must not look better.
                return -300f - 150f * left + turn * 4f;
            }
            if (o.Win)
            {
                return -cost;
            }
            now = NextTurn(now, state, o, piles, random);
            if (now.Enemies.All(e => e.Hp <= 0 || e.Minion))
            {
                return -cost;
            }
            (_, state, turnsLeft) = Play(now);
        }
        // Out of time: assume the rest of the fight goes on the way it did so far.
        float remaining = now.Enemies.Where(e => !e.Minion && !e.Bomb).Sum(e => Math.Max(0, e.Hp) + (e.Then?.Hp ?? 0));
        int hpNow = now.Hp;
        float dealt = Math.Max(1f, startHp - remaining);
        float turnsNeeded = Math.Min(40f, remaining * horizon / dealt);
        float more = Math.Max(0, start.Hp - hpNow) / (float)horizon * turnsNeeded;
        more += now.Enemies.Max(e => e.Eruption > 0 ? Math.Max(0f, e.Eruption + 3 * turnsNeeded - 20) : 0f);
        if (more >= hpNow)
        {
            return -260f - 150f * Math.Min(1f, remaining / startHp);
        }
        return -cost - 10f - more * price * 1.5f - remaining / startHp * 40f;
    }

    private sealed class Piles
    {
        public readonly List<Playable> Discard;
        public IEnumerable<Playable> Remaining => _draw;
        private List<Playable> _draw;
        private readonly int _seed;
        private int _shuffles;

        public Piles(List<Playable> draw, List<Playable> discard, int seed)
        {
            _seed = seed;
            _draw = Shuffle(draw);
            Discard = new List<Playable>(discard);
        }

        // Adds what is in the piles, without their order.
        public Snapshot ShownOn(Snapshot snap)
        {
            snap.DrawPile = _draw.OrderBy(c => c.Key, StringComparer.Ordinal).ToList();
            snap.DiscardPile = Discard.ToList();
            return snap;
        }

        public void Add(Playable card, bool toDraw)
        {
            if (toDraw)
            {
                _draw.Insert((int)(Mix(card.Number, _seed, _shuffles) % (uint)(_draw.Count + 1)), card);
            }
            else
            {
                Discard.Add(card);
            }
        }

        public void Draw(List<Playable> hand, int count)
        {
            for (int i = 0; i < count && hand.Count < 10; i++)
            {
                if (_draw.Count == 0)
                {
                    _draw = Shuffle(Discard);
                    Discard.Clear();
                    if (_draw.Count == 0)
                    {
                        return;
                    }
                }
                hand.Add(_draw[^1]);
                _draw.RemoveAt(_draw.Count - 1);
            }
        }

        // Each card gets its own random position from the seed, so adding one card to a deck
        // doesn't change the order of the others.
        private List<Playable> Shuffle(List<Playable> cards)
        {
            _shuffles++;
            return cards.OrderBy(c => Mix(c.Number, _seed, _shuffles)).ToList();
        }

        private static uint Mix(int card, int seed, int shuffle)
        {
            uint h = (uint)(card * 73856093) ^ (uint)(seed * 19349663) ^ (uint)(shuffle * 83492791);
            h = (h ^ (h >> 16)) * 0x45d9f3b;
            h = (h ^ (h >> 16)) * 0x45d9f3b;
            return h ^ (h >> 16);
        }
    }

    // The same turn, after the cards in this state were played.
    private static Snapshot After(Snapshot snap, State s, Piles piles)
    {
        Snapshot n = snap.Copy();
        n.Hp = snap.Hp - s.HpLost;
        n.Block = s.Block;
        n.Energy = s.Energy;
        n.Stars = s.Stars;
        n.OstyHp = s.Osty;
        n.Intangible = s.Intangible;
        n.Buffer = s.Buffer;
        n.Orbs = Focused(s.Orbs, s.Has(Lasting.Focus) - snap.Engine[(int)Lasting.Focus]);
        n.Engine = s.Engine;
        n.PlayedCards += s.Cards;
        n.Forged += s.Forged;
        n.StrengthBonus += s.Strength;
        n.DexterityBonus += s.Dexterity;
        n.VigorBonus = s.Vigor;
        n.StrengthPerTurn += s.StrengthPerTurn;
        n.PoisonPerTurn += s.PoisonPerTurn;
        n.DamagePerTurn += s.DamagePerTurn;
        n.NextEnergy += s.NextEnergy;
        n.NextDraw += s.NextDraw;
        n.NextBlock += s.NextBlock;
        n.EndTurnBlock += s.Plating;
        n.BlockPerCard += s.CardBlock;
        n.KeepsBlock |= s.KeepsBlock;
        n.Gambit |= s.Gambit;
        n.Sandpit += snap.Sandpit > 0 ? s.Escapes : 0;
        n.Enemies = new List<Enemy>(snap.Enemies.Count);
        for (int i = 0; i < snap.Enemies.Count; i++)
        {
            Enemy e = snap.Enemies[i].Copy();
            e.Hp = s.Hp[i];
            e.Block = s.EBlock[i];
            e.Poison = s.Poison[i];
            e.Doom = s.Doom[i];
            e.Artifact = s.Artifact[i];
            e.Slippery = s.Slippery[i];
            e.TurnCap = s.TurnCap[i];
            e.CurlUp = s.CurlUp[i];
            e.Vulnerable += s.VulnAdded[i];
            float hit = e.HitDamage - s.StrDown[i];
            e.HitDamage = Math.Max(0, (int)(e.Weak == 0 && s.WeakAdded[i] > 0 ? hit * 0.75f : hit));
            e.Weak += s.WeakAdded[i];
            e.Strength -= s.StrGone[i];
            if (s.Stunned[i])
            {
                e.HitCount = 0;
            }
            n.Enemies.Add(e);
        }
        n.Cards = new List<Playable>();
        for (int c = 0; c < snap.Cards.Count; c++)
        {
            Playable card = snap.Cards[c];
            if (c >= 64 || (s.Played & (1L << c)) == 0)
            {
                n.Cards.Add(card);
                continue;
            }
            for (int i = 0; i < card.AddsCount; i++)
            {
                piles.Add(card.Adds == StatusCard.Copy ? card : Status(card.Adds), card.AddsToDraw);
            }
            if (!card.Exhausts && !(card.Kind == CardKind.Skill && s.Has(Lasting.FreeSkills) > 0) && card.Kind is not (CardKind.Power or CardKind.Potion))
            {
                piles.Discard.Add(card);
            }
        }
        return n;
    }

    private static Playable Status(StatusCard card)
    {
        Playable p = new() { Name = card.ToString(), Id = card.ToString(), Key = "status|" + card, Cost = 99, Kind = CardKind.Other };
        switch (card)
        {
            case StatusCard.Beckon: p.Cost = 1; p.HeldHpLoss = 6; break;
            case StatusCard.Toxic: p.Cost = 1; p.Exhausts = true; p.HeldDamage = 5; break;
            case StatusCard.Slimed: p.Cost = 1; p.Exhausts = true; break;
            case StatusCard.Burn: p.HeldDamage = 2; break;
            case StatusCard.Infection: p.HeldDamage = 3; break;
            case StatusCard.Wither: p.HeldDamage = 8; break; // grows during the fight
            case StatusCard.Dazed: p.Ethereal = true; break;
            case StatusCard.Debris: p.Cost = 1; p.Exhausts = true; break;
            case StatusCard.Soul:
                p.Cost = 0;
                p.Kind = CardKind.Skill;
                p.Exhausts = true;
                p.Effects.Add(new Effect { Kind = Fx.Draw, Amount = 2 });
                break;
        }
        return p;
    }

    private static List<Orb> Focused(List<Orb> orbs, float focus) => focus == 0 ? orbs
        : orbs.Select(o => new Orb { Type = o.Type, Passive = o.Type == "PlasmaOrb" ? o.Passive : o.Passive + focus, Evoke = o.Type is "PlasmaOrb" or "DarkOrb" ? o.Evoke : o.Evoke + focus }).ToList();

    // Start-of-turn effects of lasting powers. Returns damage that lands on the enemies, one after the other.
    private static float RunEngine(Snapshot n, State s, Piles piles, Random random, ref int toDraw)
    {
        n.Engine = (float[])n.Engine.Clone();
        n.PlayedCards = 0;
        float Has(Lasting what) => n.Engine[(int)what];
        int Roll(float amount) => (int)amount + (random.NextDouble() < amount - (int)amount ? 1 : 0);

        toDraw += Roll(Has(Lasting.Draw));
        n.Energy += Roll(Has(Lasting.Energy));
        n.Block += (int)(Has(Lasting.Block) + Has(Lasting.KindsOfOrbBlock) * n.Orbs.Select(o => o.Type).Distinct().Count());
        n.OstyHp += (int)Has(Lasting.Summon);
        n.Doom += (int)Has(Lasting.SelfDoom);
        if (Has(Lasting.HpLoss) > 0)
        {
            n.Hp = Math.Max(1, n.Hp - (int)Has(Lasting.HpLoss));
            n.StrengthBonus += Has(Lasting.HurtStrength);
        }
        float everyone = (Has(Lasting.HpLoss) > 0 ? Has(Lasting.HurtDamage) : 0) + (n.Orbs.Any(o => o.Type == "FrostOrb") ? Has(Lasting.FrostDamage) : 0);
        foreach (Enemy e in n.Enemies.Where(e => e.Hp > 0))
        {
            e.Hp = Math.Max(0, e.Hp - (int)everyone);
        }
        if (Has(Lasting.Doom) > 0 && n.Enemies.Where(e => e.Hp > 0).MaxBy(e => e.Hp) is { } doomed)
        {
            doomed.Doom += (int)Has(Lasting.Doom);
            n.Block += (int)Has(Lasting.DoomBlock);
        }
        float damage = Has(Lasting.Damage);
        if (n.Orbs.Count > 0 && Has(Lasting.Loop) > 0)
        {
            Orb first = n.Orbs[0];
            n.Block += first.Type == "FrostOrb" ? (int)(first.Passive * Has(Lasting.Loop)) : 0;
            damage += first.Type == "LightningOrb" ? first.Passive * Has(Lasting.Loop) : 0;
        }
        n.Orbs = n.Orbs.Select(o => o.Type == "DarkOrb" ? new Orb { Type = o.Type, Passive = o.Passive, Evoke = o.Evoke + o.Passive } : o).ToList();
        for (int i = 0; i < (int)Has(Lasting.Lightning) + (Has(Lasting.LightningTurns) > 0 ? 1 : 0); i++)
        {
            Channel("LightningOrb", 3, 8);
        }
        for (int i = 0; i < (int)Has(Lasting.Glass); i++)
        {
            Channel("GlassOrb", 4, 8);
        }
        n.Engine[(int)Lasting.LightningTurns] = Math.Max(0, Has(Lasting.LightningTurns) - 1);
        n.Engine[(int)Lasting.Shelter] = Math.Max(0, Has(Lasting.Shelter) - 1);
        n.Engine[(int)Lasting.CardDoom] = n.Engine[(int)Lasting.Summon] = 0;
        if (n.Forged > 0 && !n.Cards.Concat(piles.Discard).Concat(piles.Remaining).Any(c => c.Id == "SovereignBlade"))
        {
            n.Cards.Add(Blade());
        }
        return damage;

        void Channel(string type, float passive, float evoke)
        {
            int slots = n.OrbSlots + (int)Has(Lasting.OrbSlots);
            if (slots <= 0)
            {
                return;
            }
            if (n.Orbs.Count >= slots)
            {
                Orb old = n.Orbs[0];
                n.Orbs.RemoveAt(0);
                n.Block += old.Type == "FrostOrb" ? (int)old.Evoke : 0;
                n.Energy += old.Type == "PlasmaOrb" ? (int)old.Evoke : 0;
                damage += old.Type is "FrostOrb" or "PlasmaOrb" ? 0 : old.Evoke + (old.Type == "LightningOrb" ? Has(Lasting.LightningDamage) : 0);
            }
            n.Orbs.Add(new Orb { Type = type, Passive = passive + Has(Lasting.Focus), Evoke = evoke + Has(Lasting.Focus) });
        }
    }

    private static Playable Blade() => new()
    {
        Name = "Sovereign Blade", Id = "SovereignBlade", Key = "SovereignBlade", Cost = 2, Kind = CardKind.Attack, NeedsTarget = true, Retain = true,
        Effects = { new Effect { Kind = Fx.Damage, Scope = Scope.Target, Powered = true, Amount = 10, PerEnemy = Enumerable.Repeat(10f, DeckLab.MostEnemies).ToArray() } }
    };

    // What a killed enemy turns into by your next turn, if it isn't gone for good.
    private static Enemy Comeback(Enemy e) =>
        e.Eruption > 0 ? new Enemy { Name = e.Name, Hp = 99999, MaxHp = 99999, Bomb = true, Weak = e.Weak, MeasuredWeak = e.Weak > 0, HitDamage = (int)(e.Eruption * (e.Weak > 0 ? 0.75f : 1f)), HitCount = 1 }
        : e.Then?.Copy() ?? e;

    private static Snapshot NextTurn(Snapshot snap, State s, Outcome o, Piles piles, Random random)
    {
        Snapshot n = After(snap, s, piles);
        n.Hp = snap.Hp - o.HpLoss;
        n.Block = (n.KeepsBlock ? o.Block : 0) + n.NextBlock + n.BlockPerTurn;
        n.OstyHp = o.OstyLeft;
        n.Buffer = o.BufferLeft;
        n.Intangible = Math.Max(0, n.Intangible - 1);
        n.EndTurnBlock = Math.Max(0, n.EndTurnBlock - 1);
        n.BlockPerAttack = 0;
        n.EndTurnDamage = 0;
        n.EndTurnHpLoss = 0;
        n.CannotDraw = false;
        n.CannotBlock = false;
        n.Energy = n.MaxEnergy + n.NextEnergy + n.Orbs.Count(b => b.Type == "PlasmaOrb");
        n.StrengthBonus += n.StrengthPerTurn - s.PassingStrength;
        n.DexterityBonus -= s.PassingDexterity;
        int toDraw = n.HandDraw + n.NextDraw;
        n.NextBlock = n.NextDraw = n.NextEnergy = 0;
        n.Sandpit = n.Sandpit > 0 ? Math.Max(1, n.Sandpit - 1) : 0;

        n.WeakTurns = Math.Max(0, n.WeakTurns - 1);
        n.FrailTurns = Math.Max(0, n.FrailTurns - 1);
        n.VulnerableTurns = Math.Max(0, n.VulnerableTurns - 1);
        foreach (Enemy e in n.Enemies.Where(e => e.Hp > 0 && e.Move >= 0))
        {
            n.WeakTurns += e.Moves[e.Move].Weak;
            n.FrailTurns += e.Moves[e.Move].Frail;
            n.VulnerableTurns += e.Moves[e.Move].Vulnerable;
        }

        float loose = RunEngine(n, s, piles, random, ref toDraw) + n.DamagePerTurn + n.Orbs.Where(b => b.Type == "LightningOrb").Sum(b => b.Passive)
            + n.Orbs.Where(b => b.Type == "GlassOrb").Sum(b => b.Passive) * 0.6f * n.Enemies.Count(e => e.Hp > 0) + n.Teammates * (9f + 6f * n.Act);
        for (int i = 0; i < n.Enemies.Count; i++)
        {
            Enemy e = n.Enemies[i];
            if (e.Hp <= 0)
            {
                n.Enemies[i] = Comeback(e);
                continue;
            }
            if (e.Bomb && e.HitCount > 0)
            {
                e.Hp = 0; // it went off
                continue;
            }
            e.Intangible = e.Flickers ? (e.Intangible > 0 ? 0 : 1) : Math.Max(0, e.Intangible - 1);
            for (int tick = 0; tick <= (int)n.Engine[(int)Lasting.MorePoison]; tick++)
            {
                e.Hp = Math.Max(0, e.Hp - e.Poison);
                e.Poison = Math.Max(0, e.Poison - 1);
            }
            e.Poison += (int)n.PoisonPerTurn;
            if (e.Doom >= e.Hp)
            {
                e.Hp = 0;
            }
            e.Vulnerable = Math.Max(0, e.Vulnerable - 1);
            e.Weak = Math.Max(0, e.Weak - 1);
            e.Block = 0;
            e.Strength += e.Growth;
            e.TurnCap = e.TurnCap >= 0 ? Math.Max(e.TurnCap, 20) : -1;
            if (e.Move >= 0)
            {
                EnemyMove done = e.Moves[e.Move];
                if (done.ForMinions)
                {
                    foreach (Enemy minion in n.Enemies.Where(m => m.Minion && m.Hp > 0))
                    {
                        minion.Strength += Math.Max(1, done.Strength);
                    }
                }
                else
                {
                    e.Strength += done.Strength;
                }
                e.Block = done.Block;
                n.StrengthBonus -= done.SapStrength;
                n.DexterityBonus -= done.SapDexterity;
                e.Intangible = Math.Max(e.Intangible, done.Fade);
                e.Eruption += done.Steam;
                e.Hp = e.Hp > 0 ? Math.Min(e.MaxHp, e.Hp + done.Heal) : 0;
                for (int j = 0; j < done.Junk; j++)
                {
                    piles.Discard.Add(Status(done.Card));
                }
                if (done.Next.Count > 0)
                {
                    e.Move = done.Next[random.Next(done.Next.Count)];
                }
                // The Queen only helps her Amalgam while it lives, and attacks once it is dead.
                if (done.Next.Any(m => e.Moves[m].ForMinions))
                {
                    bool helped = n.Enemies.Any(m => m.Minion && m.Hp > 0);
                    List<int> options = done.Next.Where(m => e.Moves[m].ForMinions == helped).ToList();
                    e.Move = options.Count > 0 ? options[random.Next(options.Count)] : e.Move;
                }
                EnemyMove next = e.Moves[e.Move];
                float hit = next.Damage / (e.MeasuredWeak ? 0.75f : 1f);
                e.HitDamage = Math.Max(0, (int)((hit * (snap.MeasuredVulnerable ? 1 / 1.5f : 1f) + e.Strength) * (n.VulnerableTurns > 0 ? 1.5f : 1f) * (e.Weak > 0 ? 0.75f : 1f)));
                e.HitCount = next.Hits;
            }
            if (loose > 0)
            {
                int dealt = (int)Math.Min(loose, e.Hp);
                e.Hp -= dealt;
                loose -= dealt;
            }
            if (e.Hp <= 0)
            {
                n.Enemies[i] = Comeback(e);
            }
        }

        // Dead segments grow back unless all of them are down.
        if (n.Enemies.Any(e => e.Regrow > 0 && e.Hp > 0))
        {
            foreach (Enemy e in n.Enemies.Where(e => e.Regrow > 0 && e.Hp <= 0 && ++e.Down >= 2))
            {
                e.Hp = e.Regrow;
                e.Down = e.Poison = e.Doom = 0;
            }
        }

        List<Playable> hand = new();
        foreach (Playable card in n.Cards)
        {
            if (card.Retain || n.Engine[(int)Lasting.KeepHand] > 0 && card.Kind is CardKind.Attack or CardKind.Skill or CardKind.Power)
            {
                hand.Add(card);
            }
            else if (card.Kind != CardKind.Potion && !card.Ethereal)
            {
                piles.Discard.Add(card);
            }
        }
        piles.Draw(hand, toDraw);
        n.Cards = hand;
        n.HandSpace = 10 - hand.Count;
        return n;
    }

}
