namespace SpireCoach.Combat;

// What your relics do during a fight, as plain numbers, so the planner can play them out.
// The amounts don't change during a fight; the counters do.
public sealed class Charms
{
    // Every third Attack of a turn.
    public int FanBlock, KusarigamaDamage;
    public int Kunai, Shuriken;
    // Every third Skill of a turn.
    public int OpenerDamage;
    // Every tenth Attack (energy, or double damage) and Skill, and every fourth card.
    public int NunchakuEnergy, ForkBlock, ClubDraw;
    public bool PenNib;
    // Powers.
    public int FirstPowerBlock, PowerDamage, PowerDraw, PowerEnergy;
    // Other cards.
    public int AttackBlock, ExhaustDamage, HelmetBlock, KillEnergy, KillDraw;
    public bool Rainbow;
    public int MostCards = 99;
    // The first Block card: once a fight, or every other turn.
    public bool Vambrace, Legion;
    // The end of your turn.
    public int NoBlockBlock, NoAttackBlock, HandBlock, ShieldDamage, CalendarDamage;
    public bool FirstOrbTwice;
    // The next turn.
    public int IdleEnergy, SavedEnergy, FewCardsDraw;
    public bool KeepEnergy, KeepHand;
    public int KeepBlock;
    // HP you lose.
    public int LessLoss, MostLoss = 9999;
    // The start of turn 2 and 3.
    public int Block2, Block3, Energy2, Energy3, Strong3;
    // Osty: summoned before the fight, then every turn (revived if dead).
    public int FirstSummon, TurnSummon;
    // Every so many turns.
    public int FlowerEnergy, FakeFlowerEnergy, PendulumDraw, PollenDraw;
    // The start of every turn.
    public int Block, Draw, Damage;
    public float Strength, EnemyStrength;
    public bool TurnDamage;
    // Nothing but the start of the turn draws cards.
    public bool NoExtraDraw;

    public Counters Start;

    public struct Counters
    {
        public int Turn;
        // This turn.
        public int Attacks, Skills, Powers, Rainbows;
        // Over the whole run or fight.
        public int AttackTally, NibTally, SkillTally, CardTally, PowersEver;
        public int Flower, FakeFlower, Pendulum, Pollen;
        // Turns until the next first Block card counts double.
        public int LegionIn;
        public bool VambraceUsed;
    }

    // Whether the numbers on the cards already include the doubled Attack or Block.
    public bool NibMeasured, BlockMeasured;
}
