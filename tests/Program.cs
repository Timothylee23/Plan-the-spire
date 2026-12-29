using System.Diagnostics;
using SpireCoach.Combat;

int failed = 0;

Playable Card(string name, int cost, CardKind kind, bool target, params Effect[] effects) =>
    new() { Name = name, Id = name, Key = name, Cost = cost, Kind = kind, NeedsTarget = target, Effects = effects.ToList() };
Effect Hit(float n, int enemies = 1, int hits = 1, Scope scope = Scope.Target) =>
    new() { Kind = Fx.Damage, Scope = scope, Powered = true, Hits = hits, PerEnemy = Enumerable.Repeat(n, enemies).ToArray() };
Playable Strike(int enemies = 1) => Card("Strike", 1, CardKind.Attack, true, Hit(6, enemies));
Playable Defend() => Card("Defend", 1, CardKind.Skill, false, new Effect { Kind = Fx.Block, Amount = 5 });
Playable Bash(int enemies = 1) => Card("Bash", 2, CardKind.Attack, true, Hit(8, enemies), new Effect { Kind = Fx.Power, Scope = Scope.Target, Power = "VulnerablePower", Amount = 2 });
Playable Inflame() => Card("Inflame", 1, CardKind.Power, false, new Effect { Kind = Fx.Power, Scope = Scope.Self, Power = "StrengthPower", Amount = 2 });
Enemy Foe(int hp, int dmg, int hits = 1) => new() { Name = "Foe", Hp = hp, MaxHp = hp, HitDamage = dmg, HitCount = dmg > 0 ? hits : 0 };
Snapshot Fight(int energy, Enemy[] foes, params Playable[] cards) =>
    new() { Hp = 60, MaxHp = 80, Energy = energy, Enemies = foes.ToList(), Cards = cards.ToList() };
string Show(Plan p) => string.Join(", ", p.Steps.Select(s => s.Card.Name + (s.Target >= 0 ? $">{s.Target}" : ""))) + $" | dmg {p.DamageDealt} loss {p.HpLoss}";
void Check(string what, Snapshot s, Func<Plan, bool> ok)
{
    Stopwatch w = Stopwatch.StartNew();
    Plan p = Planner.Solve(s);
    bool pass = ok(p);
    failed += pass ? 0 : 1;
    Console.WriteLine($"{(pass ? "ok  " : "FAIL")} {what}: {Show(p)} ({w.ElapsedMilliseconds} ms)");
}
int Index(Plan p, string name) => p.Steps.FindIndex(s => s.Card.Name == name);
int Count(Plan p, string name) => p.Steps.Count(s => s.Card.Name == name);

Check("attacks when the enemy isn't attacking", Fight(3, [Foe(50, 0)], Strike(), Strike(), Strike(), Defend(), Defend()), p => Count(p, "Strike") == 3);
Check("blocks a big hit", Fight(3, [Foe(80, 15)], Strike(), Strike(), Defend(), Defend(), Defend()), p => p.HpLoss == 0);
Check("takes lethal over blocking", Fight(3, [Foe(18, 30)], Strike(), Strike(), Strike(), Defend(), Defend()), p => p.Lethal);
Check("applies Vulnerable before attacking", Fight(3, [Foe(60, 0)], Strike(), Bash(), Strike()), p => Index(p, "Bash") == 0 && Index(p, "Strike") == 1);
Check("Vulnerable math: 8 + 9", Fight(3, [Foe(60, 0)], Strike(), Bash()), p => p.DamageDealt == 17);
Check("plays Strength first", Fight(3, [Foe(60, 0)], Strike(), Strike(), Inflame()), p => Index(p, "Inflame") == 0 && p.DamageDealt == 16);
Check("kills the one enemy it can", Fight(2, [Foe(40, 8), Foe(12, 8)], Strike(2), Strike(2)), p => p.Steps.All(s => s.Target == 1) && p.Kills.Count == 1);
Check("survives instead of racing", new Snapshot { Hp = 10, MaxHp = 80, Energy = 2, Enemies = { Foe(40, 14) }, Cards = { Strike(), Strike(), Defend(), Defend() } }, p => !p.Dies && Count(p, "Defend") >= 1);
Check("uses a potion only to survive", new Snapshot { Hp = 10, MaxHp = 80, Energy = 1, Enemies = { Foe(40, 20) }, Cards = { Strike(), Defend(),
    new Playable { Name = "Block Potion", Key = "p", Kind = CardKind.Potion, PotionCost = 16, Effects = { new Effect { Kind = Fx.Block, Amount = 12 } } } } }, p => !p.Dies && Index(p, "Block Potion") >= 0);
Playable Random(Drink when) => new() { Name = "Attack Potion", Key = "r", Kind = CardKind.Potion, Drink = when };
Check("opens a boss fight with a random card potion", new Snapshot { Hp = 80, MaxHp = 80, Energy = 1, Boss = true, Enemies = { Foe(200, 6) }, Cards = { Strike(), Random(Drink.Early) } }, p => Index(p, "Attack Potion") == 0);
Check("keeps it in an easy fight", new Snapshot { Hp = 80, MaxHp = 80, Energy = 1, Enemies = { Foe(30, 6) }, Cards = { Strike(), Random(Drink.Early) } }, p => Index(p, "Attack Potion") < 0);
Playable Buff(string power, int amount = 1) => new() { Name = power, Key = power, Cost = 1, Kind = CardKind.Power, Effects = { new Effect { Kind = Fx.Power, Power = power, Amount = amount } } };
Snapshot With(Snapshot s, Lasting what, float amount) { s.Engine[(int)what] = amount; return s; }
Check("Echo Form doubles the first card", With(Fight(1, [Foe(40, 0)], Strike()), Lasting.Echo, 1), p => p.DamageDealt == 12);
Check("Feel No Pain blocks on exhaust", With(Fight(1, [Foe(40, 10)], new Playable { Name = "Burnt", Key = "b", Cost = 0, Kind = CardKind.Skill, Exhausts = true }), Lasting.ExhaustBlock, 4), p => p.HpLoss == 6);
Check("Corruption makes Skills free", With(Fight(0, [Foe(40, 10)], Defend()), Lasting.FreeSkills, 1), p => Index(p, "Defend") >= 0);
Check("Sleight of Flesh hurts on debuffs", With(Fight(1, [Foe(9, 10)], new Playable { Name = "Curse", Key = "c", Cost = 1, Kind = CardKind.Skill, NeedsTarget = true, Effects = { new Effect { Kind = Fx.Power, Power = "WeakPower", Amount = 1, Scope = Scope.Target } } }), Lasting.DebuffDamage, 9), p => p.Lethal);
Check("long fight: sets up extra energy first", new Snapshot { Hp = 80, MaxHp = 80, Energy = 1, Boss = true, Enemies = { Solid(220, 6) }, Cards = { Strike(), Buff("PyrePower") }, DrawPile = Enumerable.Range(0, 12).Select(_ => Strike()).ToList() }, p => Index(p, "PyrePower") == 0);
Enemy Solid(int hp, int hit) { Enemy e = Foe(hp, hit); e.Moves = [new EnemyMove { Damage = hit, Hits = 1, Next = { 0 } }]; e.Move = 0; return e; }
Snapshot Doomed(int hp) => new() { Hp = hp, MaxHp = 80, Act = 3, NextBoss = "AEONGLASS_BOSS" };
float[] hopeless = Planner.Compare([(Doomed(15), Enumerable.Range(0, 10).Select(_ => Strike()).ToList()), (Doomed(75), Enumerable.Range(0, 10).Select(_ => Strike()).ToList())], 60, 0, 0, 1);
Check("more HP is better even in a hopeless fight", Fight(1, [Foe(6, 0)], Strike()), _ => hopeless[1] > hopeless[0]);
Check("saves the potion otherwise", Fight(1, [Foe(40, 6)], Strike(), Defend(),
    new Playable { Name = "Block Potion", Key = "p", Kind = CardKind.Potion, PotionCost = 16, Effects = { new Effect { Kind = Fx.Block, Amount = 12 } } }), p => Index(p, "Block Potion") < 0);
Check("energy card enables a bigger play", Fight(0, [Foe(60, 0)], Bash(), Card("Wisp", 0, CardKind.Skill, false, new Effect { Kind = Fx.Energy, Amount = 2 })), p => p.Steps.Count == 2);
Check("poison that kills stops the attack", Fight(1, [Foe(5, 20)], Card("Deadly Poison", 1, CardKind.Skill, true, new Effect { Kind = Fx.Power, Scope = Scope.Target, Power = "PoisonPower", Amount = 5 }), Defend()), p => p.HpLoss == 0);
Check("Body Slam after blocking", Fight(2, [Foe(60, 0)], Card("BodySlam", 1, CardKind.Attack, true, Hit(0)), Card("Wall", 1, CardKind.Skill, false, new Effect { Kind = Fx.Block, Amount = 12 })), p => p.DamageDealt == 12);
Check("Weak reduces a multi-hit", Fight(1, [Foe(60, 8, 3)], Card("Neutralize", 1, CardKind.Attack, true, Hit(3), new Effect { Kind = Fx.Power, Scope = Scope.Target, Power = "WeakPower", Amount = 1 }), Strike()), p => p.Incoming == 18);
Check("empty hand ends the turn", Fight(3, [Foe(60, 8)]), p => p.Steps.Count == 0);
Check("AoE beats single target on a group", Fight(1, [Foe(20, 5), Foe(20, 5), Foe(20, 5)], Strike(3), Card("Cleave", 1, CardKind.Attack, false, Hit(6, 3, 1, Scope.AllEnemies))), p => Index(p, "Cleave") == 0);

Enemy Special(Action<Enemy> set) { Enemy e = Foe(60, 0); set(e); return e; }
Check("Slippery: each hit does 1", Fight(2, [Special(e => e.Slippery = 9)], Strike(), Card("Multi", 1, CardKind.Attack, true, Hit(3, 1, 4))), p => p.DamageDealt == 5);
Check("damage cap per hit", Fight(1, [Special(e => e.HitCap = 9)], Card("Big", 1, CardKind.Attack, true, Hit(30))), p => p.DamageDealt == 9);
Check("damage cap per turn", Fight(3, [Special(e => e.TurnCap = 10)], Strike(), Strike(), Strike()), p => p.DamageDealt == 10);
Check("Thorns cost HP", Fight(1, [Special(e => e.Thorns = 3)], Card("Big", 1, CardKind.Attack, true, Hit(20))), p => p.HpLoss == 3);
Check("Curl Up blocks the second attack", Fight(2, [Special(e => e.CurlUp = 6)], Strike(), Strike()), p => p.DamageDealt == 6);
Check("one Skill only when Smoggy", Fight(3, [Foe(60, 30)], new Playable[] { Defend(), Defend(), Defend() }.Select(c => { c.OnlyFirstSkill = true; return c; }).ToArray()), p => p.Steps.Count == 1);
Snapshot pit = Fight(1, [Foe(60, 10)], Strike(), Defend(), new Playable { Name = "FranticEscape", Id = "FranticEscape", Key = "f", Cost = 1, Kind = CardKind.Other });
pit.Sandpit = 1;
Check("escapes the sandpit", pit, p => p.Steps[0].Card.Name == "FranticEscape" && !p.Dies);

Snapshot gambit = Fight(1, [Foe(60, 8)], Strike(), Card("Wall", 1, CardKind.Skill, false, new Effect { Kind = Fx.Block, Amount = 8 }));
gambit.Gambit = true;
Check("The Gambit: must block everything", gambit, p => p.Steps[0].Card.Name == "Wall" && !p.Dies);

Check("blocks before killing an exploding enemy", Fight(2, [new Enemy { Name = "Bomb", Hp = 6, MaxHp = 30, Explosive = 5 }, Foe(60, 0)], Strike(2), Defend()), p => p.HpLoss == 0 && p.Kills.Count == 1);
Check("plays a card that hurts to hold", Fight(1, [Foe(60, 0)], Strike(), new Playable { Name = "Beckon", Id = "Beckon", Key = "b", Cost = 1, Kind = CardKind.Other, HeldHpLoss = 6 }), p => p.Steps[0].Card.Name == "Beckon");

// An enemy that charges for a turn, then hits hard, with a deck that can kill it just in time.
Enemy boss = Foe(120, 6);
boss.Moves = new() { new() { Damage = 6, Hits = 1, Next = { 1 } }, new() { Strength = 3, Next = { 2 } }, new() { Damage = 30, Hits = 1, Next = { 0 } } };
boss.Move = 0;
Snapshot longFight = Fight(3, [boss], Strike(), Strike(), Defend(), Defend(), Inflame());
longFight.Boss = true;
longFight.DrawPile = new() { Strike(), Strike(), Strike(), Defend(), Defend(), Bash() };
Check("long fight: sets up Strength early", longFight, p => Index(p, "Inflame") >= 0);
Enemy weak = Foe(30, 6);
weak.Moves = new() { new() { Damage = 6, Hits = 1, Next = { 0 } } };
weak.Move = 0;
Snapshot longHand = Fight(3, [weak, weak.Copy(), weak.Copy()], Strike(3), Strike(3), Strike(3), Defend(), Defend(), Bash(3), Inflame());
longHand.DrawPile = Enumerable.Range(0, 20).Select(i => i % 2 == 0 ? Strike(3) : Defend()).ToList();
Check("lookahead with three enemies stays fast", longHand, p => p.Steps.Count > 0);

Snapshot big = Fight(6, [Foe(60, 8), Foe(60, 8), Foe(60, 8), Foe(60, 8)]);
for (int i = 0; i < 10; i++)
{
    Playable c = Card("C" + i, i % 3, CardKind.Attack, true, Hit(4 + i, 4));
    big.Cards.Add(c);
}
Check("full hand, four enemies, stays fast", big, p => p.Steps.Count > 0);

// Killing it sets off an explosion that can't be survived yet, so wait behind Block while it's weak.
Enemy giant = Foe(6, 10);
giant.Eruption = 30;
giant.Moves = new() { new() { Damage = 10, Hits = 1, Next = { 0 } } };
giant.Move = 0;
Snapshot eruption = new() { Hp = 25, MaxHp = 80, Energy = 2, MaxEnergy = 3, Boss = true, Enemies = { giant }, Cards = { Strike(), Defend(), Defend() } };
eruption.DrawPile = new() { Card("Wall", 1, CardKind.Skill, false, new Effect { Kind = Fx.Block, Amount = 12 }), Card("Wall", 1, CardKind.Skill, false, new Effect { Kind = Fx.Block, Amount = 12 }), Defend(), Defend(), Defend() };
Check("a kill that explodes isn't a win", eruption, p => !p.Lethal && !p.Dies);

// The explosion only grows, so stalling far from the kill is wrong.
Enemy full = Foe(180, 0);
full.MaxHp = 250;
full.Eruption = 40;
full.Moves = new() { new() { Steam = 3, Next = { 1 } }, new() { Damage = 14, Hits = 1, Steam = 3, Next = { 0 } } };
full.Move = 0;
Snapshot stall = new() { Hp = 70, MaxHp = 80, Energy = 3, MaxEnergy = 3, Boss = true, Enemies = { full }, Cards = { Strike(), Defend(), Defend(), Strike(), Defend() } };
stall.DrawPile = Enumerable.Range(0, 15).Select(i => i % 5 < 3 ? Strike(14) : Defend()).ToList();
Check("doesn't stall against a growing explosion", stall, p => Count(p, "Strike") == 2);

// Relics.
Snapshot Relic(Snapshot s, Charms charms, Charms.Counters count = default) { s.Charms = charms; s.Count = count; return s; }
Check("every third Attack blocks", Relic(Fight(3, [Foe(90, 4)], Strike(), Strike(), Strike()), new Charms { FanBlock = 4 }), p => p.HpLoss == 0);
Check("counts the Attacks played before", Relic(Fight(1, [Foe(90, 4)], Strike()), new Charms { FanBlock = 4 }, new() { Attacks = 2 }), p => p.HpLoss == 0);
Check("tenth Attack gives energy", Relic(Fight(1, [Foe(90, 0)], Strike(), Strike()), new Charms { NunchakuEnergy = 1 }, new() { AttackTally = 9 }), p => p.DamageDealt == 12);
Check("tenth Attack hits twice as hard, whatever the card shows", Relic(Fight(2, [Foe(90, 0)], Strike(), Strike()), new Charms { PenNib = true }, new() { NibTally = 8 }), p => p.DamageDealt == 18);
Check("no Block gives Block", Relic(Fight(0, [Foe(90, 6)], Strike()), new Charms { NoBlockBlock = 6 }), p => p.HpLoss == 0);
Check("six cards a turn at most", Relic(Fight(9, [Foe(90, 0)], Enumerable.Range(0, 8).Select(_ => Strike()).ToArray()), new Charms { MostCards = 6 }), p => p.Steps.Count == 6);
Check("only the first Block card is doubled", Relic(Fight(2, [Foe(90, 30)], Enumerable.Range(0, 2).Select(_ => Card("Wall", 1, CardKind.Skill, false, new Effect { Kind = Fx.Block, Amount = 10 })).ToArray()), new Charms { Vambrace = true, BlockMeasured = true }), p => p.BlockAtEnd == 15);
Check("loses one HP less for each hit", Relic(Fight(0, [Foe(90, 5, 3)], Strike()), new Charms { LessLoss = 1 }), p => p.HpLoss == 12);

// Dread mode practice fights: tougher bosses, and the act's Dominion on the other fights.
void Truth(string what, bool ok)
{
    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}");
    failed += ok ? 0 : 1;
}
Snapshot Run(bool dread, string dominion) => new() { Hp = 70, MaxHp = 80, Energy = 3, MaxEnergy = 3, Act = 1, Zone = "OVERGROWTH", NextBoss = "CEREMONIAL_BEAST_BOSS", Dread = dread, Dominion = dominion };
Truth("Dread boss has its extra HP", DeckLab.Fights(Run(true, "CEREMONIAL_BEAST_BOSS"))[2][0].Enemies[0].MaxHp == 292 && DeckLab.Fights(Run(false, ""))[2][0].Enemies[0].MaxHp == 262);
Truth("the boss fight has no Dominion", DeckLab.Fights(Run(true, "CEREMONIAL_BEAST_BOSS"))[2][0].Enemies[0].Growth == 0);
Truth("Kaiser Crab's Dominion plates the hallway", DeckLab.Fights(Run(true, "KAISER_CRAB_BOSS"))[0][0].Enemies.All(e => e.Plating == 7 && e.Block == 7));
Truth("Kin's Dominion weakens you", DeckLab.Fights(Run(true, "THE_KIN_BOSS"))[1].All(f => f.WeakTurns == 2 && f.FrailTurns == 2));
Truth("Vantom's Dominion: Slippery 2 on elites, 1 in the hallway", DeckLab.Fights(Run(true, "VANTOM_BOSS")) is var v && v[0][0].Enemies.All(e => e.Slippery == 1) && v[1].All(f => f.Enemies.All(e => e.Slippery == 2)));
Snapshot Insatiable(bool dread) => DeckLab.Fights(new Snapshot { Hp = 70, MaxHp = 80, Act = 2, NextBoss = "THE_INSATIABLE_BOSS", Dread = dread })[2][0];
Truth("the Insatiable's Sandpit: 4 turns, 3 in Dread, with 6 Frantic Escapes", Insatiable(false).Enemies[0].Moves[0] is { Sandpit: 4, Junk: 6, Card: StatusCard.Escape } && Insatiable(true).Enemies[0].Moves[0].Sandpit == 3);
Truth("the Insatiable liquifies only once", Insatiable(false).Enemies[0].Moves[^1].Next.SequenceEqual(new[] { 1 }));
List<Playable> basic = Enumerable.Range(0, 10).Select(i => i < 5 ? Card("Cleave", 1, CardKind.Attack, false, Hit(9, 3, 1, Scope.AllEnemies)) : Defend()).ToList();
float calm = Planner.Dangers(Run(false, ""), basic, 8)[0], miasma = Planner.Dangers(Run(true, "THE_INSATIABLE_BOSS"), basic, 8)[0];
Truth($"the Insatiable's Dominion makes hallways cost more ({calm:0.00} -> {miasma:0.00})", miasma > calm);

Console.WriteLine(failed == 0 ? "All passed." : $"{failed} FAILED");
return failed;
