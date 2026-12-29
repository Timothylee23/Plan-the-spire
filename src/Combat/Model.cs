namespace SpireCoach.Combat;

// Plain data describing one moment of a fight. Nothing here touches the game, so the planner
// can run on a background thread and be tested without the game running.

public enum Fx
{
    Damage, Block, Power, Draw, Energy, Stars, HpLoss, Heal, Orb, Evoke, Summon, Forge, Shiv, Stun, Other
}

public enum Scope { Self, Target, AllEnemies, RandomEnemy }

// Numbered like in tools/gen-moves.js.
public enum StatusCard { Plain, Beckon, Burn, Infection, Wither, Slimed, Dazed, Wound, Toxic, Soul, Debris, Copy, Escape }

// When to drink a potion whose effect can't be calculated.
public enum Drink { Calculated, Always, Early, Trouble }

public enum CardKind { Attack, Skill, Power, Other, Potion }

public sealed class Effect
{
    public Fx Kind;
    public Scope Scope;
    public float Amount;
    // Damage per hit against each enemy with everything currently active already applied.
    public float[]? PerEnemy;
    public int Hits = 1;
    public bool HitsAreX;
    public bool AmountIsX;
    // Attack damage: affected by Strength, Vulnerable and Vigor. False for potions and other flat damage.
    public bool Powered;
    public bool Unblockable;
    public string Power = "";
    // Only works when the target has this: "Poison", "Vulnerable" or "Attack" (it is about to attack).
    public string Needs = "";
}

public sealed class Playable
{
    public Playable Copy() => (Playable)MemberwiseClone();
    private static int _made;
    // Tells copies apart, so the same card can land in the same place in two compared shuffles.
    public int Number = Interlocked.Increment(ref _made);

    public string Name = "";
    // Same key = interchangeable copies, so the search only tries one of them.
    public string Key = "";
    // Game class name, for the few cards whose numbers change while a turn is being planned.
    public string Id = "";
    public int Slot;
    public CardKind Kind;
    public int Cost;
    public bool CostsX;
    public int StarCost;
    public bool NeedsTarget;
    public bool Exhausts;
    // The game highlights it in gold: its bonus condition is met right now.
    public bool Boosted;
    public bool NeedsOsty;
    // Unleash and Protector hit for Osty's HP on top: the HP Osty had when the card was read (0 outside a fight).
    public int OstyRead;
    // Burn-style cards: what it costs you to still hold this at the end of the turn.
    public int HeldDamage, HeldHpLoss;
    public bool Retain, Ethereal;
    // Enemy debuffs that lock cards once another one is played.
    public bool OnlyFirstSkill, OnlyFirstCard, OnlyOneBound;
    public float PotionCost;
    // A potion whose effect can't be calculated, such as "choose 1 of 3 random cards": drunk by rule instead.
    public Drink Drink;
    // Value the effect list can't express, for example a card that only creates other cards.
    public float ExtraValue;
    // Cards it creates during the fight.
    public int Makes;
    // What it puts in your discard pile (or shuffles into the draw pile).
    public StatusCard Adds;
    public int AddsCount;
    public bool AddsToDraw;
    public List<Effect> Effects = new();
}

// One move in an enemy's pattern, and which moves can follow it (an even choice between them).
public sealed class EnemyMove
{
    public int Damage, Hits, Strength, Block, Junk;
    // Which status card it adds, and the Strength and Dexterity it takes from you for good.
    public StatusCard Card;
    public int SapStrength, SapDexterity;
    // Turns the enemy can't be hurt for more than 1 per hit, and what it adds to its final explosion.
    public int Fade, Steam;
    public int Heal;
    // Its status cards are shuffled into your draw pile instead of going to the discard pile (Aeonglass in Dread).
    public bool ToDraw;
    // Turns until it eats you (the Insatiable's Sandpit), set by this move.
    public int Sandpit;
    // Debuffs it puts on you.
    public int Weak, Frail, Vulnerable;
    // It strengthens the minions instead of itself, and is only used while one is alive.
    public bool ForMinions;
    public List<int> Next = new();
}

public sealed class Enemy
{
    // The pattern as any player can learn it. Random choices are never peeked at. -1 = not known.
    public List<EnemyMove> Moves = new();
    public int Move = -1;
    // Strength gained since the numbers in Moves were read, and whether Weak was already in them.
    public float Strength;
    public bool MeasuredWeak, MeasuredVulnerable;

    public string Name = "";
    public Enemy Copy() => (Enemy)MemberwiseClone();

    public int Hp, MaxHp, Block;
    public int Vulnerable, Weak, Poison, Doom, Artifact;
    public bool Minion;
    // Damage it deals the turn after it dies (Waterfall Giant), and whether it is that explosion waiting to happen.
    public int Eruption;
    public bool Bomb;
    // What it comes back as when killed (Test Subject). Null for nearly everything.
    public Enemy? Then;
    public bool Returns => Eruption > 0 || Then != null;
    // Turns left of taking only 1 per hit, and whether it switches that on and off every turn.
    public int Intangible;
    public bool Flickers;
    // HP a dead Decimillipede segment comes back with while another one lives, and how long it has been down.
    public int Regrow, Down;
    public bool Hittable = true;
    // This turn's attack on you, with everything currently active already applied.
    public int HitDamage, HitCount;
    // Defences: most HP one hit can take (0 = no limit), hits left that only do 1, HP it can still lose
    // this turn (-1 = no limit), Block it gains after the first card that hurts it.
    public int HitCap, Slippery, TurnCap = -1, CurlUp;
    // Punishments: damage to you per attack hit, junk cards per attack hit, Strength per Skill played.
    // Damage to you when it dies, and Strength it gains every turn.
    public int Thorns, JunkPerHit, Enrage, Explosive, Growth;
    // Block it gains at the end of each of its turns, 1 less every turn (Kaiser Crab's Dominion in Dread).
    public int Plating;
}

public sealed class Orb
{
    public string Type = "";
    public float Passive, Evoke;
}

public sealed class Snapshot
{
    public Snapshot Copy() => (Snapshot)MemberwiseClone();

    public int Hp, MaxHp, Block, Energy, Stars;
    public int OstyHp;
    // Whether the cards' and enemies' numbers already include your Weak, Frail and Vulnerable, and how long
    // each lasts. They only matter for looking ahead, when one runs out or a new one arrives.
    public bool Weak, MeasuredFrail, MeasuredVulnerable;
    public int WeakTurns, FrailTurns, VulnerableTurns;
    public float DealScale => (WeakTurns > 0 ? 0.75f : 1f) / (Weak ? 0.75f : 1f);
    public float BlockScale => (FrailTurns > 0 ? 0.75f : 1f) / (MeasuredFrail ? 0.75f : 1f);
    public float TakenScale => (VulnerableTurns > 0 ? 1.5f : 1f) / (MeasuredVulnerable ? 1.5f : 1f);
    public int Intangible, Buffer;
    public int OrbSlots;
    public List<Orb> Orbs = new();
    // Block gained and damage taken at the end of your turn, before enemies act.
    public int EndTurnBlock;
    // Block from a relic at the start of every turn.
    public int BlockPerTurn;
    public int EndTurnDamage;
    public int EndTurnHpLoss;
    public int BlockPerCard, BlockPerAttack, BlockPerExhaust;
    public int HandSpace = 5;
    public bool KeepsBlock;
    public bool CannotDraw, CannotBlock;
    // Turns until the Insatiable's sandpit kills you outright (0 = no sandpit). Frantic Escape adds one.
    public int Sandpit;
    // The Gambit: any unblocked attack damage kills you for the rest of the fight.
    public bool Gambit;
    // For looking ahead: what's in the piles (in no particular order) and what each turn brings.
    public List<Playable> DrawPile = new(), DiscardPile = new();
    public int MaxEnergy = 3, HandDraw = 5;
    public float StrengthBonus, DexterityBonus, VigorBonus;
    public float StrengthPerTurn, PoisonPerTurn, DamagePerTurn;
    public int NextEnergy, NextDraw, NextBlock;
    public int Teammates;
    public float ShivDamage = 4;
    public int Act = 1;
    public bool Boss, Elite;
    // Another boss follows right after this fight, without healing.
    public bool MoreToCome;
    // Where you are (OVERGROWTH, HIVE...), for practice fights against its elites.
    public string Zone = "";
    // The boss the map shows for this act, for practice fights.
    public string NextBoss = "", SecondBoss = "";
    // Dread mode: the bosses are tougher, and the act's Dominion (named by its boss) changes every other fight.
    public bool Dread;
    public string Dominion = "";
    // Dominion effects that last through the fight: damage at the end of each turn that grows by 1 every
    // turn (the Insatiable), a Wither drawn every turn that deals this much in hand (Aeonglass), Weak,
    // Vulnerable and Frail coming next turn (the Queen), Strength and Dexterity lost next turn (Lagavulin).
    public int Miasma, WitherDraw, ComingDebuff, ComingSap;
    // Status cards shuffled into the draw pile when a practice fight starts (Soul Fysh's Dominion).
    public int StartBeckons;
    // Lasting effects (see Engine.cs). Those already in force when the fight was read are included.
    public float[] Engine = new float[(int)Lasting.Count];
    // Cards already played this turn, Doom on you, and Forge not yet in the Sovereign Blade's number.
    public int PlayedCards, Doom;
    public float Forged;
    public List<Enemy> Enemies = new();
    public bool PotionsFull;
    // Potions used this turn.
    public int PotionsDrunk;
    public Charms Charms = new();
    public Charms.Counters Count;
    // What relics do to every enemy at the start of a practice fight.
    public int StartVulnerable, StartWeak, StartDamage;
    public List<Playable> Cards = new();
}

public sealed class Step
{
    public required Playable Card;
    public int Target = -1;
}

public sealed class Plan
{
    public List<Step> Steps = new();
    public float Score;
    public float BaselineScore;
    public int DamageDealt;
    public int BlockAtEnd;
    public int HpLoss;
    public int HpLossIfNothing;
    public int Incoming;
    public bool Lethal;
    public bool Dies;
    public List<string> Kills = new();
    public bool DrawsCards;
}
