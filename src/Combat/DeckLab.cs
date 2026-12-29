namespace SpireCoach.Combat;

// Plays a whole deck through typical fights of an act, to compare decks with each other.
public static partial class Planner
{
    private const int LabThreads = 4, LabHorizon = 14;

    // Average result over the act's typical fights, in HP (higher is better). Decks that share
    // cards also share their shuffles, so even small differences between them mean something.
    public static float[] CompareDecks(Snapshot player, List<List<Playable>> decks, int rounds) =>
        player.Act >= 3 // the two last bosses end the run, so they count for more than elites and hallways
            ? Compare(decks.Select(d => (player, d)).ToList(), rounds, 0.2f, 0.2f, 0.6f)
            : Compare(decks.Select(d => (player, d)).ToList(), rounds, 0.3f, 0.3f, 0.4f);

    // The same for any mix of player state and deck, weighing hallway, elite and boss fights.
    public static float[] Compare(List<(Snapshot Player, List<Playable> Deck)> decks, int rounds, params float[] weights)
    {
        float[,] total = Practice(decks, rounds, weights);
        return Enumerable.Range(0, decks.Count).Select(d => Enumerable.Range(0, rounds).Average(r => total[d, r])).ToArray();
    }

    // HP a typical hallway fight and an elite fight cost this deck, as a share of max HP (1 = death).
    public static float[] Dangers(Snapshot player, List<Playable> deck, int rounds)
    {
        List<(Snapshot, List<Playable>)> one = new() { (player, deck) };
        float Share(params float[] weights)
        {
            float[,] total = Practice(one, rounds, weights);
            return Enumerable.Range(0, rounds).Average(r => Math.Min(1f, -total[0, r] / player.MaxHp));
        }
        return new[] { Share(1, 0, 0), Share(0, 1, 0) };
    }

    // How often this deck beats the act's boss, 0 to 1. A lost fight always costs far more than 150.
    public static float BossOdds(Snapshot player, List<Playable> deck, int rounds)
    {
        float[,] total = Practice(new() { (player, deck) }, rounds, 0, 0, 1);
        return Enumerable.Range(0, rounds).Count(r => total[0, r] > -150) / (float)rounds;
    }

    // One fight of this deck against a boss, for tools/Arena. Same convention as Simulate: 0 is a win without losing HP.
    public static float BossFight(Snapshot player, List<Playable> deck, string boss, int seed, bool carefully)
    {
        player = player.Copy();
        player.NextBoss = boss;
        player.SecondBoss = "";
        Snapshot start = DeckLab.Fights(player)[2][0];
        Piles piles = new(deck, new List<Playable>(), seed);
        Deal(start, piles);
        (_, State state, float turnsLeft) = carefully ? Choose(piles.ShownOn(start)) : Search(start, QuickBeam, null);
        return Simulate(start, state, turnsLeft, piles, new Random(seed), 30, carefully);
    }

    private static float[,] Practice(List<(Snapshot Player, List<Playable> Deck)> decks, int rounds, params float[] weights)
    {
        Snapshot[][][] versions = decks.Select(d => DeckLab.Fights(d.Player)).ToArray();
        float[,] total = new float[decks.Count, rounds];
        Parallel.For(0, decks.Count * rounds, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 4, 1, LabThreads) }, n =>
        {
            int deck = n % decks.Count, round = n / decks.Count;
            Snapshot[][] fights = versions[deck];
            for (int f = 0; f < fights.Length; f++)
            {
                if (weights[f] <= 0)
                {
                    continue;
                }
                int seed = round * 7919 + f * 104729 + 31;
                Snapshot start = fights[f][round % fights[f].Length].Copy();
                start.Enemies = start.Enemies.Select(e => e.Copy()).ToList();
                Piles piles = new(decks[deck].Deck, new List<Playable>(), seed);
                Deal(start, piles);
                (_, State state, float turnsLeft) = Search(start, QuickBeam, null);
                total[deck, round] += weights[f] * Simulate(start, state, turnsLeft, piles, new Random(seed), LabHorizon);
            }
        });
        return total;
    }
}

public static class DeckLab
{
    public const int MostEnemies = 5;

    // Typical hallway groups, the zone's elites and the act's boss (the map shows which one is
    // coming), with their real numbers on high Ascension, and in Dread mode with the act's Dominion.
    public static Snapshot[][] Fights(Snapshot player)
    {
        Snapshot[] typical = Typical(player);
        Snapshot[][] fights =
        {
            new[] { typical[0] },
            Elites(player.Zone) is { } elites ? elites.Select(e => Fight(player, false, e)).ToArray() : new[] { typical[1] },
            Bosses(player) is { Length: > 0 } bosses ? bosses : new[] { typical[2] }
        };
        if (player.Dread)
        {
            fights[0].ToList().ForEach(f => Dominate(f, player.Dominion, false));
            fights[1].ToList().ForEach(f => Dominate(f, player.Dominion, true));
            if (Boss(player.NextBoss, false) == null)
            {
                fights[2].ToList().ForEach(f => f.Enemies.ForEach(e => e.Hp = e.MaxHp = (int)(e.Hp * 1.08f))); // the typical boss: Dread adds about 8% HP
            }
        }
        return fights;
    }

    // What the act's Dominion does to a hallway or elite fight in Dread. The boss fight has none.
    private static void Dominate(Snapshot s, string dominion, bool elite)
    {
        bool group = s.Enemies.Count > 1;
        foreach (Enemy e in s.Enemies)
        {
            switch (dominion)
            {
                case "VANTOM_BOSS": e.Slippery += elite ? 2 : 1; break;
                case "CEREMONIAL_BEAST_BOSS": e.Growth += 1; break;
                case "WATERFALL_GIANT_BOSS": e.Explosive += group ? 3 : elite ? 7 : 5; break;
                case "KAISER_CRAB_BOSS": e.Plating += 7; e.Block += 7; break;
                case "TEST_SUBJECT_BOSS":
                    e.Strength += 3;
                    e.HitDamage += e.HitCount > 0 ? 3 : 0;
                    break;
            }
        }
        switch (dominion)
        {
            case "THE_KIN_BOSS": s.WeakTurns += 2; s.FrailTurns += 2; break;
            case "QUEEN_BOSS": s.ComingDebuff = 3; break;
            case "LAGAVULIN_MATRIARCH_BOSS": s.ComingSap = 1; break;
            case "THE_INSATIABLE_BOSS": s.Miasma = 3; s.EndTurnDamage += 3; break; // 2 + the turn number
            case "AEONGLASS_BOSS": s.WitherDraw = 3; break;
            case "SOUL_FYSH_BOSS": s.StartBeckons = 1; break;
            // A choice of Sloth (3 cards a turn) or Amnesia (2 fewer cards and 1 less energy on the first turn).
            case "KNOWLEDGE_DEMON_BOSS": s.Energy -= 1; s.NextDraw -= 2; break;
        }
    }

    private static Snapshot[] Bosses(Snapshot player)
    {
        List<Snapshot> fights = new();
        foreach (string name in new[] { player.NextBoss, player.SecondBoss })
        {
            if (Boss(name, player.Dread) is { } boss)
            {
                fights.Add(Fight(player, true, boss));
            }
        }
        fights.SkipLast(1).ToList().ForEach(f => f.MoreToCome = true);
        return fights.ToArray();
    }

    private static List<Enemy>[]? Elites(string zone) => zone switch
    {
        "OVERGROWTH" => new[]
        {
            With(Solo(90, M(19), M(4, 3)), e => e.Growth = 1),
            new() { Pattern(132, 2, M(0), M(0, 0, 10), M(15)) },
            Enumerable.Range(0, 4).Select(i => Servant(Pattern(20, 3, M(0), M(0), M(0), M(7), M(0, 0, 2, 1)))).Prepend(Make(67, 0, M(5, 4), M(0, 0, 0, 3))).ToList()
        },
        "UNDERDOCKS" => new[]
        {
            With(Enumerable.Range(0, 4).Select(i => Make(30, i, M(5), M(7), M(1, 3), M(0, 0, 3))).ToList(), e => e.CurlUp = 7),
            With(Solo(80, M(16), M(16), M(11, 1, 4), M(8, 2)), e => e.TurnCap = 20),
            Solo(150, M(18), M(6, 3), M(18), M(6, 3), M(0), M(0))
        },
        "HIVE" => new[]
        {
            With(Enumerable.Range(0, 3).Select(i => Make(49, i, M(6, 2), Curse(M(9), 1), M(7, 1, 2))).ToList(), e => e.Regrow = 25),
            With(Solo(165, M(3, 8), M(20), M(0, 0, 2)), e => e.JunkPerHit = 1),
            Solo(171, M(17), M(17), M(6, 3), M(12))
        },
        "GLORY" => new[]
        {
            new() { Make(108, 0, M(0, 0, 3), M(10, 2), M(17)), Make(97, 0, M(0), M(17), M(4, 3)), Make(89, 0, M(7), M(0), M(11), M(0), M(40)) },
            new() { Pattern(320, 1, M(30), Adds(StatusCard.Burn, M(12, 1, 0, 4)), Blocks(15, M(0, 0, 5)), M(40)) },
            Solo(254, M(31), M(7, 4), Curse(M(19), 2, 0, 2))
        },
        _ => null
    };

    // In Dread (d) bosses have more HP, Strength, Slippery and so on, as the game's code gives them.
    private static List<Enemy>? Boss(string name, bool d)
    {
        int Plus(int value, int dread) => d ? value + dread : value;
        return name switch
        {
            "VANTOM_BOSS" => With(Solo(183, M(8), M(7, 2), M(30, 1, 0, 3), M(0, 0, Plus(2, 1))), e => e.Slippery = Plus(9, 2)),
            // In Dread, once its Plow is broken it also gains 2 Strength every turn.
            "CEREMONIAL_BEAST_BOSS" => Solo(Plus(262, 30), M(0), M(20, 1, Plus(2, 1)), M(20, 1, Plus(2, 1)), M(20, 1, Plus(2, 1)), M(20, 1, Plus(2, 1)), M(0, 0, Plus(0, 2)), M(17, 1, Plus(0, 2)), M(19, 1, Plus(4, 2))),
            "THE_KIN_BOSS" => Kin(d),
            "WATERFALL_GIANT_BOSS" => new() { Pattern(250, 1, Steam(20, M(0)), Steam(Plus(3, 1), Curse(M(16), 1)), Steam(Plus(3, 1), M(11)), Steam(Plus(3, 1), new EnemyMove { Heal = 15 }), Steam(Plus(3, 1), M(26)), Steam(Plus(3, 1), M(14))) },
            "SOUL_FYSH_BOSS" => Solo(221, Adds(StatusCard.Beckon, M(0, 0, 0, Plus(2, 1))), M(18), Adds(StatusCard.Beckon, M(8, 1, 0, 1)), new EnemyMove { Fade = 1 }, Curse(M(15), 0, 0, 3)),
            "LAGAVULIN_MATRIARCH_BOSS" => new() { Pattern(Plus(233, 22), 2, Blocks(12, M(0)), Blocks(12, M(0)), M(21), M(10, 2), Blocks(Plus(14, 2), M(Plus(14, 2))), new EnemyMove { Strength = 2, SapStrength = Plus(2, 1), SapDexterity = Plus(2, 1) }) },
            // Liquify once: the Sandpit eats you in 4 turns (3 in Dread) unless Frantic Escapes put it off. Then it repeats.
            "THE_INSATIABLE_BOSS" => new() { Pattern(Plus(341, 20), 1, Liquify(Adds(StatusCard.Escape, M(0, 0, 0, 6)), d ? 3 : 4), M(9, 2), M(31), M(0, 0, 3), M(9, 2)) },
            "KNOWLEDGE_DEMON_BOSS" => Solo(399, M(0), M(18), M(9, 3), new EnemyMove { Damage = 13, Hits = 1, Strength = 3, Heal = 30 }),
            "KAISER_CRAB_BOSS" => With(new() { Make(219, 0, M(14), M(4), Curse(M(7, 2), 2, 2), M(0, 0, 3), M(14)), Make(209, 0, M(4), M(20), M(0, 0, 3), M(Plus(35, 5)), M(0)) }, e => { e.Plating = e.Block = Plus(0, 14); }),
            "QUEEN_BOSS" => new() { Queen(d), Servant(Pattern(211, 2, M(Plus(32, 5)), M(22), M(8, 3), M(16), M(16))) },
            "TEST_SUBJECT_BOSS" => With(Solo(111, M(22), Curse(M(16), 0, 0, 1)), e => { e.Enrage = Plus(3, 1); e.Then = SecondForm(true, d); }),
            "AEONGLASS_BOSS" => With(Solo(535, Blocks(33, M(26)), M(12, 2), Adds(StatusCard.Wither, M(0, 0, 5, Plus(4, 1)))), e => { e.Artifact = 3; e.Moves[2].ToDraw = d; }),
            _ => null
        };
    }

    // Test Subject gets up twice. The second form hits once more every turn; the third can only be hurt every other turn.
    // In Dread the second form's claws hit once more, and the third form's growl gives 3 more Strength.
    public static Enemy SecondForm(bool tough, bool dread = false)
    {
        int more = dread ? 1 : 0;
        Enemy e = Pattern(tough ? 212 : 200, 5, M(11, 3 + more), M(11, 4 + more), M(11, 5 + more), M(11, 6 + more), M(11, 7 + more), M(11, 8 + more));
        e.Then = ThirdForm(tough, dread);
        return e;
    }

    public static Enemy ThirdForm(bool tough, bool dread = false)
    {
        Enemy e = Make(tough ? 313 : 300, 0, M(11, 3), M(45), Adds(StatusCard.Burn, M(0, 0, dread ? 6 : 3, 5)));
        e.Flickers = true;
        return e;
    }

    private static EnemyMove Curse(EnemyMove move, int weak, int frail = 0, int vulnerable = 0)
    {
        (move.Weak, move.Frail, move.Vulnerable) = (weak, frail, vulnerable);
        return move;
    }

    private static EnemyMove Adds(StatusCard card, EnemyMove move)
    {
        move.Card = card;
        return move;
    }

    private static EnemyMove Blocks(int amount, EnemyMove move)
    {
        move.Block = amount;
        return move;
    }

    private static EnemyMove Liquify(EnemyMove move, int turns)
    {
        move.Sandpit = turns;
        return move;
    }

    private static EnemyMove Steam(int amount, EnemyMove move)
    {
        move.Steam = amount;
        return move;
    }

    // In Dread the Queen starts with both of her first two moves at once, and strengthens her Amalgam by 2.
    private static Enemy Queen(bool dread)
    {
        Enemy queen = Pattern(419, 3, M(0), Curse(M(0), 99, 99, 99), new EnemyMove { Block = 20, Strength = dread ? 2 : 1, ForMinions = true }, M(4, 5), M(18), M(0, 0, 2));
        queen.Moves[1].Next = new() { 2, 3 };
        queen.Moves[2].Next = new() { 2, 3 };
        queen.Move = dread ? 1 : 0;
        return queen;
    }

    // In Dread the Kin bring a third follower.
    private static List<Enemy> Kin(bool dread)
    {
        List<Enemy> kin = Solo(199, Curse(M(9), 0, 1), Curse(M(9), 1), M(3, 3), M(0, 0, 3));
        for (int i = 0; i < (dread ? 3 : 2); i++)
        {
            kin.Add(Servant(Make(62, i % 2, M(5), M(2, 2), M(0, 0, 3))));
        }
        return kin;
    }

    private static List<Enemy> With(List<Enemy> enemies, Action<Enemy> change)
    {
        enemies.ForEach(change);
        return enemies;
    }

    private static Enemy Servant(Enemy e)
    {
        e.Minion = true;
        return e;
    }

    private static Snapshot[] Typical(Snapshot player) => player.Act switch
    {
        1 => new[] { Fight(player, false, Group(3, 24, 7, 10)), Fight(player, false, Solo(100, M(17), M(4, 3, 1))), Fight(player, true, Solo(190, M(8), M(7, 2), M(30), M(0, 0, 2))) },
        2 => new[] { Fight(player, false, Group(3, 48, 10, 14)), Fight(player, false, Solo(165, M(18, 1, 1), M(6, 3), M(10, 1, 2))), Fight(player, true, Solo(320, M(9, 2), M(28), M(0, 0, 2), M(9, 2))) },
        _ => new[] { Fight(player, false, Group(3, 65, 13, 19)), Fight(player, false, Solo(260, M(24), M(9, 3), M(14, 1, 3))), Fight(player, true, Solo(420, M(12, 2, 1), M(32), M(0, 0, 3), M(7, 4))) }
    };

    private static EnemyMove M(int damage, int hits = 1, int strength = 0, int junk = 0) => new() { Damage = damage, Hits = damage > 0 ? hits : 0, Strength = strength, Junk = junk };

    private static Snapshot Fight(Snapshot player, bool boss, List<Enemy> enemies)
    {
        Snapshot s = player.Copy();
        s.Boss = boss;
        foreach (Enemy e in enemies)
        {
            (e.Vulnerable, e.Weak) = (player.StartVulnerable, player.StartWeak);
            e.HitDamage = player.StartWeak > 0 ? (int)(e.HitDamage * 0.75f) : e.HitDamage;
            e.Hp -= player.StartDamage + player.Charms.Damage;
        }
        s.Enemies = enemies;
        return s;
    }

    private static List<Enemy> Solo(int hp, params EnemyMove[] moves) => new() { Make(hp, 0, moves) };

    private static List<Enemy> Group(int count, int hp, int light, int heavy) =>
        Enumerable.Range(0, count).Select(i => Make(hp, i % 3, M(light), M(heavy), M(0, 0, 1))).ToList();

    // After the last move, the pattern goes back to the given one instead of the first.
    private static Enemy Pattern(int hp, int back, params EnemyMove[] moves)
    {
        Enemy e = Make(hp, 0, moves);
        moves[^1].Next[0] = back;
        return e;
    }

    private static Enemy Make(int hp, int first, params EnemyMove[] moves)
    {
        for (int i = 0; i < moves.Length; i++)
        {
            moves[i].Next.Add((i + 1) % moves.Length);
        }
        return new Enemy { Name = "Enemy", Hp = hp, MaxHp = hp, Moves = moves.ToList(), Move = first, HitDamage = moves[first].Damage, HitCount = moves[first].Hits };
    }
}
