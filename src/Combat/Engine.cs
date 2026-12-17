namespace SpireCoach.Combat;

// Effects of powers that last for the rest of the fight, so the planner can play them out.
// An "engine" is an array with one amount for each of these.
public enum Lasting
{
    // Every turn.
    Draw, Energy, Block, HpLoss, SelfDoom, Doom, Damage, Summon, KindsOfOrbBlock, FrostDamage, Lightning, Glass, Loop, KeepHand,
    // The first cards of each turn are played twice.
    Echo,
    // Orbs.
    Focus, LightningDamage,
    // When something happens.
    PowerEnergy, PowerLightning, DebuffDamage, DoomBlock, BlockDamage, DamageDoom, HitPoison, MakeStrength, MakeBlock, StarBlock,
    ExhaustDraw, ExhaustBlock, HurtStrength, HurtDamage, MorePoison, FreeSkills, ShivDamage,
    // Only for a while: halves hits from Vulnerable enemies, turns of Lightning left, Doom for each card played this turn.
    Shelter, LightningTurns, CardDoom, OrbSlots,
    Count
}

public static class Engine
{
    // What one turn of one point of it is worth, roughly in HP. Only a rule of thumb: the look-ahead plays it out.
    private static readonly float[] Worth = new float[(int)Lasting.Count];

    // Power: what it does, and how much for each point of the power (or a fixed amount).
    private static readonly Dictionary<string, (Lasting What, float PerPoint, float Fixed)[]> Powers = new()
    {
        ["MachineLearningPower"] = [(Lasting.Draw, 1, 0)], ["ToolsOfTheTradePower"] = [(Lasting.Draw, 0.8f, 0)], ["TyrannyPower"] = [(Lasting.Draw, 1.1f, 0)],
        ["SpectrumShiftPower"] = [(Lasting.Draw, 0.7f, 0)], ["CallOfTheVoidPower"] = [(Lasting.Draw, 0.9f, 0)], ["CreativeAiPower"] = [(Lasting.Draw, 0.8f, 0)],
        ["AggressionPower"] = [(Lasting.Draw, 1, 0)], ["PaleBlueDotPower"] = [(Lasting.Draw, 0.6f, 0)], ["PagestormPower"] = [(Lasting.Draw, 0.5f, 0)],
        ["IterationPower"] = [(Lasting.Draw, 0.3f, 0)], ["DemesnePower"] = [(Lasting.Draw, 1, 0), (Lasting.Energy, 1, 0)], ["PyrePower"] = [(Lasting.Energy, 1, 0)],
        ["FriendshipPower"] = [(Lasting.Energy, 1, 0)], ["OrbitPower"] = [(Lasting.Energy, 0.8f, 0)], ["VoidFormPower"] = [(Lasting.Energy, 1.3f, 0)],
        ["CrimsonMantlePower"] = [(Lasting.Block, 1, 0), (Lasting.HpLoss, 0, 1)], ["InfernoPower"] = [(Lasting.HurtDamage, 1, 0), (Lasting.HpLoss, 0, 1)],
        ["CountdownPower"] = [(Lasting.Doom, 1, 0)], ["NeurosurgePower"] = [(Lasting.SelfDoom, 1, 0)], ["HailstormPower"] = [(Lasting.FrostDamage, 1, 0)],
        ["StampedePower"] = [(Lasting.Damage, 8, 0)], ["FocusPower"] = [(Lasting.Focus, 1, 0)], ["StormPower"] = [(Lasting.PowerLightning, 1, 0)],
        ["SubroutinePower"] = [(Lasting.PowerEnergy, 1, 0)], ["LoopPower"] = [(Lasting.Loop, 1, 0)], ["LightningRodPower"] = [(Lasting.LightningTurns, 1, 0)],
        ["SpinnerPower"] = [(Lasting.Glass, 1, 0)], ["EchoFormPower"] = [(Lasting.Echo, 1, 0)], ["WellLaidPlansPower"] = [(Lasting.KeepHand, 1, 0)],
        ["JuggernautPower"] = [(Lasting.BlockDamage, 1, 0)], ["ShroudPower"] = [(Lasting.DoomBlock, 1, 0)], ["SleightOfFleshPower"] = [(Lasting.DebuffDamage, 1, 0)],
        ["ReaperFormPower"] = [(Lasting.DamageDoom, 1, 0)], ["ArsenalPower"] = [(Lasting.MakeStrength, 1, 0)], ["PillarOfCreationPower"] = [(Lasting.MakeBlock, 1, 0)],
        ["ChildOfTheStarsPower"] = [(Lasting.StarBlock, 1, 0)], ["DarkEmbracePower"] = [(Lasting.ExhaustDraw, 1, 0)], ["FeelNoPainPower"] = [(Lasting.ExhaustBlock, 1, 0)],
        ["RupturePower"] = [(Lasting.HurtStrength, 1, 0)], ["EnvenomPower"] = [(Lasting.HitPoison, 1, 0)], ["CoolantPower"] = [(Lasting.KindsOfOrbBlock, 1, 0)],
        ["ThunderPower"] = [(Lasting.LightningDamage, 1, 0)], ["AccelerantPower"] = [(Lasting.MorePoison, 1, 0)], ["CorruptionPower"] = [(Lasting.FreeSkills, 1, 0)],
        ["ColossusPower"] = [(Lasting.Shelter, 1, 0)], ["SummonNextTurnPower"] = [(Lasting.Summon, 1, 0)], ["AccuracyPower"] = [(Lasting.ShivDamage, 1, 0)], ["OrbSlots"] = [(Lasting.OrbSlots, 1, 0)]
    };

    static Engine()
    {
        void Set(Lasting what, float worth) => Worth[(int)what] = worth;
        Set(Lasting.Draw, 3.5f); Set(Lasting.Energy, 5); Set(Lasting.Block, 0.8f); Set(Lasting.HpLoss, -1); Set(Lasting.SelfDoom, -0.6f); Set(Lasting.Doom, 0.6f);
        Set(Lasting.Damage, 0.6f); Set(Lasting.KindsOfOrbBlock, 1.5f); Set(Lasting.FrostDamage, 0.7f); Set(Lasting.Glass, 3); Set(Lasting.Loop, 2.5f); Set(Lasting.KeepHand, 4);
        Set(Lasting.Echo, 9); Set(Lasting.Focus, 2.5f); Set(Lasting.LightningDamage, 0.4f); Set(Lasting.PowerEnergy, 2); Set(Lasting.PowerLightning, 2);
        Set(Lasting.DebuffDamage, 0.8f); Set(Lasting.DoomBlock, 1.2f); Set(Lasting.BlockDamage, 1.2f); Set(Lasting.DamageDoom, 9); Set(Lasting.HitPoison, 4);
        Set(Lasting.MakeStrength, 2); Set(Lasting.MakeBlock, 1); Set(Lasting.StarBlock, 1.5f); Set(Lasting.ExhaustDraw, 3); Set(Lasting.ExhaustBlock, 1);
        Set(Lasting.HurtStrength, 2); Set(Lasting.HurtDamage, 0.7f); Set(Lasting.MorePoison, 4); Set(Lasting.FreeSkills, 7); Set(Lasting.ShivDamage, 1.2f); Set(Lasting.OrbSlots, 1.5f);
    }

    public static bool Knows(string power) => Powers.ContainsKey(power);

    // Adds a power to the engine and returns what it is worth over the given number of turns.
    public static float Add(float[] engine, string power, float amount, float turns)
    {
        float worth = 0;
        foreach ((Lasting what, float perPoint, float flat) in Powers[power])
        {
            float more = perPoint * amount + flat;
            engine[(int)what] += more;
            worth += more * Worth[(int)what] * turns;
        }
        return worth;
    }
}
