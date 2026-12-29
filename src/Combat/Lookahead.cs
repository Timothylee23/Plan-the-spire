using System.Diagnostics;

namespace SpireCoach.Combat;

// Looks past this turn: takes the most promising plays, then plays out the rest of the fight
// many times with randomly drawn hands against the enemies' known patterns, and recommends the
// play that ends best on average.
public static partial class Planner
{
    private const int Horizon = 10, BossHorizon = 14;
    public static int QuickBeam = 12; // practice fights: how wide the quick search of a turn is

    public static int FirstRounds = 30, FinalRounds = 160, TimeLimitMs = 900;
    public static bool LookAhead = true;
    // Every card gets its best play considered, not only the plays that look best at once.
    public static bool TryEveryCard = true;
    public static int LastRounds;
    public static float FinalPrice = 1f; // HP worth in the last boss fight (0.4 lost more exams)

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
            // Without trouble, one a turn, and not at the first of two bosses unless hurting: the second one needs them too.
            Drink.Early => trouble || snap.PotionsDrunk == 0 && (snap.Boss && (!snap.MoreToCome || hurting) || (snap.Elite || snap.PotionsFull) && hurting),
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
            LastRounds = runs.Max();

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

    private static IEnumerable<string> CardsOf(State? s)
    {
        for (; s?.Card != null; s = s.Prev)
        {
            yield return s.Card.Key;
        }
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
        if (TryEveryCard)
        {
            HashSet<string> covered = new(picked.SelectMany(CardsOf));
            foreach (State s in all.OrderByDescending(s => s.Score))
            {
                if (picked.Count >= 18)
                {
                    break;
                }
                List<string> cards = CardsOf(s).ToList();
                if (cards.Any(c => !covered.Contains(c)) && !picked.Contains(s))
                {
                    picked.Add(s);
                    covered.UnionWith(cards);
                }
            }
        }
        return picked;
    }

    // Plays the fight on from the given end of turn. Higher is better; 0 is a win without losing HP.
    // How practice fights ended, for tools/Arena: died, won, out of time and lost, out of time and fine; then turns played.
    public static readonly int[] Endings = new int[5];
    public static Action<string>? Trace;

    private static float Simulate(Snapshot start, State state, float turnsLeft, Piles piles, Random random, int horizon = Horizon, bool carefully = false)
    {
        // Carefully: every turn is chosen the way the coach does it. Only for tools/Arena, since it takes long.
        (State, State, float) Play(Snapshot turn) => carefully ? Choose(piles.ShownOn(turn)) : Search(turn, QuickBeam, null);

        Snapshot now = start;
        float cost = 0;
        float price = start.Boss && !start.MoreToCome ? FinalPrice : 1f; // nothing comes after the last boss
        int startHp = Math.Max(1, start.Enemies.Where(e => !e.Minion && !e.Bomb).Sum(e => e.Hp));
        for (int turn = 0; turn < horizon; turn++)
        {
            int before = now.Hp;
            // Drawing cards in the middle of the turn: draw them for real and keep playing.
            for (int again = 0; again < 3 && state.Drawn > 0; again++)
            {
                if (Trace != null)
                {
                    List<string> part = new();
                    for (State? p = state; p?.Card != null; p = p.Prev) part.Insert(0, p.Card.Name);
                    Trace($"   part: energy {now.Energy} hand [{string.Join(", ", now.Cards.Select(c => c.Name))}] play [{string.Join(", ", part)}] drew {state.Drawn}");
                }
                now = After(now, state, piles);
                int drawn = state.Drawn;
                now.Cards = now.Cards.Where(c => c.Kind != CardKind.Potion).ToList();
                piles.Draw(now.Cards, drawn);
                (_, state, turnsLeft) = Play(now);
            }
            Evaluate(now, state, turnsLeft, out Outcome o);
            if (Trace != null)
            {
                List<string> played = new();
                for (State? p = state; p?.Card != null; p = p.Prev) played.Insert(0, p.Card.Name);
                Trace($"t{turn + 1} hp {now.Hp} osty {now.OstyHp}->{state.Osty} energy {now.Energy} hand [{string.Join(", ", now.Cards.Select(c => c.Name))}] play [{string.Join(", ", played)}] lose {o.HpLoss} | foes {string.Join(" ", now.Enemies.Select((e, i) => $"{e.Name}:{state.Hp[i]}/{e.Hp} doom {state.Doom[i]}"))}");
            }
            int hp = now.Hp - o.HpLoss;
            cost += Math.Max(before - hp, 0) * price * (1f + (1f - Math.Clamp((float)hp / now.MaxHp, 0f, 1f)));
            if (hp <= 0 || o.Deadly || now.Doom >= hp)
            {
                float left = now.Enemies.Select((e, i) => e.Minion || e.Bomb ? 0 : Math.Max(0, state.Hp[i])).Sum() / (float)startHp;
                // Not counting the HP lost: having less to lose must not look better.
                Interlocked.Increment(ref Endings[0]); Interlocked.Add(ref Endings[4], turn + 1);
                return -300f - 150f * left + turn * 4f;
            }
            if (o.Win)
            {
                Interlocked.Increment(ref Endings[1]); Interlocked.Add(ref Endings[4], turn + 1);
                return -cost;
            }
            now = NextTurn(now, state, o, piles, random);
            if (now.Enemies.All(e => e.Hp <= 0 || e.Minion))
            {
                Interlocked.Increment(ref Endings[1]); Interlocked.Add(ref Endings[4], turn + 1);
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
        Interlocked.Increment(ref Endings[more >= hpNow ? 2 : 3]); Interlocked.Add(ref Endings[4], horizon);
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
        n.Count.Attacks += s.Attacks;
        n.Count.Skills += s.Skills;
        n.Count.Powers += s.Powers;
        n.Count.Rainbows += s.Rainbows;
        n.Count.AttackTally += s.Attacks;
        n.Count.NibTally += s.Attacks;
        n.Count.SkillTally += s.Skills;
        n.Count.CardTally += s.Cards;
        n.Count.PowersEver += s.Powers;
        if (s.BlockCards > 0)
        {
            n.Count.VambraceUsed = true;
            n.Count.LegionIn = n.Count.LegionIn <= 0 ? 2 : n.Count.LegionIn;
        }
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
            if (card.Id == "FranticEscape")
            {
                Playable dearer = card.Copy();
                dearer.Cost++;
                dearer.Key = card.Key + "+";
                piles.Discard.Add(dearer);
            }
            else if (!card.Exhausts && !(card.Kind == CardKind.Skill && s.Has(Lasting.FreeSkills) > 0) && card.Kind is not (CardKind.Power or CardKind.Potion))
            {
                piles.Discard.Add(card);
            }
        }
        return n;
    }

    // A practice fight's first hand, with what the fight starts with besides the deck.
    private static void Deal(Snapshot start, Piles piles)
    {
        for (int i = 0; i < start.StartBeckons; i++)
        {
            Playable beckon = Status(StatusCard.Beckon);
            beckon.Number = -1 - i; // the same place in every deck's shuffle
            piles.Add(beckon, true);
        }
        start.Cards = new List<Playable>();
        int draw = start.HandDraw + start.NextDraw;
        if (start.WitherDraw > 0)
        {
            start.Cards.Add(Wither(start.WitherDraw));
            draw--;
        }
        piles.Draw(start.Cards, draw);
        start.NextDraw = 0;
    }

    // The Wither Aeonglass's Dominion puts on top of the draw pile every turn.
    private static Playable Wither(int damage)
    {
        Playable p = Status(StatusCard.Wither);
        p.HeldDamage = damage;
        return p;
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
            // Puts off the Insatiable's Sandpit by a turn; costs 1 more each time it is played.
            case StatusCard.Escape: p.Name = "Frantic Escape"; p.Id = "FranticEscape"; p.Cost = 1; break;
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

    // Relics at the end of your turn and the start of the next one. Returns damage that lands on the enemies, one after the other.
    private static float NewTurn(Snapshot n, State s, Outcome o, ref int toDraw)
    {
        Charms c = n.Charms;
        float damage = s.Block + n.EndTurnBlock >= 10 ? c.ShieldDamage : 0;
        float everyone = n.Count.Turn == 7 ? c.CalendarDamage : 0;
        damage += c.FirstOrbTwice && s.Orbs.Count > 0 && s.Orbs[0].Type == "LightningOrb" ? s.Orbs[0].Passive : 0;
        n.Energy += n.Count.Attacks == 0 ? c.IdleEnergy : 0;
        n.Energy += s.Energy > 0 ? c.SavedEnergy : 0;
        toDraw += n.PlayedCards <= 3 ? c.FewCardsDraw : 0;

        n.Count.Turn++;
        n.Count.Attacks = n.Count.Skills = n.Count.Powers = n.Count.Rainbows = 0;
        n.Count.LegionIn--;
        n.Block += c.Block + (n.Count.Turn == 2 ? c.Block2 : n.Count.Turn == 3 ? c.Block3 : 0);
        n.OstyHp += c.TurnSummon;
        n.Energy += n.Count.Turn == 2 ? c.Energy2 : n.Count.Turn == 3 ? c.Energy3 : 0;
        n.StrengthBonus += c.Strength + (n.Count.Turn == 3 ? c.Strong3 : 0);
        n.DexterityBonus += n.Count.Turn == 3 ? c.Strong3 : 0;
        n.Energy += ++n.Count.Flower % 3 == 0 ? c.FlowerEnergy : 0;
        n.Energy += ++n.Count.FakeFlower % 5 == 0 ? c.FakeFlowerEnergy : 0;
        toDraw += c.Draw + (++n.Count.Pendulum % 3 == 0 ? c.PendulumDraw : 0) + (++n.Count.Pollen % 4 == 0 ? c.PollenDraw : 0);
        everyone += c.Damage + (c.TurnDamage ? n.Count.Turn : 0);
        foreach (Enemy e in n.Enemies.Where(e => e.Hp > 0))
        {
            e.Hp = Math.Max(0, e.Hp - (int)everyone);
            e.Strength += (int)c.EnemyStrength;
        }
        return damage;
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
        n.Block = (n.KeepsBlock ? o.Block : Math.Min(o.Block, n.Charms.KeepBlock)) + n.NextBlock + n.BlockPerTurn;
        n.OstyHp = o.OstyLeft;
        n.Buffer = o.BufferLeft;
        n.Intangible = Math.Max(0, n.Intangible - 1);
        n.EndTurnBlock = Math.Max(0, n.EndTurnBlock - 1);
        n.BlockPerAttack = 0;
        n.EndTurnDamage = 0;
        n.EndTurnHpLoss = 0;
        if (n.Miasma > 0)
        {
            n.Miasma++;
            n.EndTurnDamage += n.Miasma;
        }
        n.CannotDraw = n.Charms.NoExtraDraw;
        n.CannotBlock = false;
        n.Energy = (n.Charms.KeepEnergy ? s.Energy : 0) + n.MaxEnergy + n.NextEnergy + n.Orbs.Count(b => b.Type == "PlasmaOrb");
        n.StrengthBonus += n.StrengthPerTurn - s.PassingStrength;
        n.DexterityBonus -= s.PassingDexterity;
        n.StrengthBonus -= n.ComingSap;
        n.DexterityBonus -= n.ComingSap;
        n.ComingSap = 0;
        int toDraw = n.HandDraw + n.NextDraw;
        float relicDamage = NewTurn(n, s, o, ref toDraw);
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
        n.WeakTurns += n.ComingDebuff;
        n.FrailTurns += n.ComingDebuff;
        n.VulnerableTurns += n.ComingDebuff;
        n.ComingDebuff = 0;
        List<Playable> toHand = new();

        float loose = RunEngine(n, s, piles, random, ref toDraw) + relicDamage + n.DamagePerTurn + n.Orbs.Where(b => b.Type == "LightningOrb").Sum(b => b.Passive)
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
            e.Plating = Math.Max(0, e.Plating - 1);
            e.Block = e.Plating;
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
                e.Block += done.Block;
                n.StrengthBonus -= done.SapStrength;
                n.DexterityBonus -= done.SapDexterity;
                e.Intangible = Math.Max(e.Intangible, done.Fade);
                e.Eruption += done.Steam;
                e.Hp = e.Hp > 0 ? Math.Min(e.MaxHp, e.Hp + done.Heal) : 0;
                n.Sandpit = done.Sandpit > 0 ? done.Sandpit : n.Sandpit;
                for (int j = 0; j < done.Junk; j++)
                {
                    // Soul Fysh's Beckon move shuffles one Beckon into the draw pile and puts the other in the
                    // discard pile. In Dread a third one goes straight into your hand.
                    bool beckons = done.Card == StatusCard.Beckon && done.Junk >= 2;
                    if (beckons && done.Junk >= 3 && j == 1)
                    {
                        toHand.Add(Status(done.Card));
                        continue;
                    }
                    // The Insatiable's Liquify shuffles half its Frantic Escapes into the draw pile.
                    piles.Add(Status(done.Card), done.ToDraw || beckons && j == 0 || done.Card == StatusCard.Escape && j < done.Junk / 2);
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
            if (card.Retain || n.Charms.KeepHand && card.Kind != CardKind.Potion && !card.Ethereal || n.Engine[(int)Lasting.KeepHand] > 0 && card.Kind is CardKind.Attack or CardKind.Skill or CardKind.Power)
            {
                hand.Add(card);
            }
            else if (card.Kind != CardKind.Potion && !card.Ethereal)
            {
                piles.Discard.Add(card);
            }
        }
        hand.AddRange(toHand.Take(10 - hand.Count));
        if (n.WitherDraw > 0 && toDraw > 0 && hand.Count < 10)
        {
            hand.Add(Wither(n.WitherDraw));
            toDraw--;
        }
        piles.Draw(hand, toDraw);
        n.Cards = hand;
        n.HandSpace = 10 - hand.Count;
        return n;
    }

}
