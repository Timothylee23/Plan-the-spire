using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using SpireCoach.Combat;

namespace SpireCoach;

// Turns your relics into numbers the planner can work with.
public static class Relics
{
    public static void Read(Player player, Snapshot s, bool fighting)
    {
        Charms c = new();
        Charms.Counters n = new() { Turn = fighting ? player.PlayerCombatState!.TurnNumber : 1, LegionIn = 0 };
        foreach (RelicModel relic in player.Relics)
        {
            Add(relic, c, ref n, fighting);
        }
        if (fighting)
        {
            foreach (var play in CombatManager.Instance.History.CardPlaysFinished.Where(p => p.CardPlay.Player == player && p.HappenedThisTurn(player.Creature.CombatState)))
            {
                n.Attacks += play.CardPlay.Card.Type == CardType.Attack ? 1 : 0;
                n.Skills += play.CardPlay.Card.Type == CardType.Skill ? 1 : 0;
                n.Powers += play.CardPlay.Card.Type == CardType.Power ? 1 : 0;
            }
            n.Rainbows = n.Attacks > 0 && n.Skills > 0 && n.Powers > 0 ? 1 : 0;
            n.PowersEver = CombatManager.Instance.History.CardPlaysFinished.Count(p => p.CardPlay.Player == player && p.CardPlay.Card.Type == CardType.Power);
            c.NibMeasured = c.PenNib && n.NibTally % 10 == 9;
            c.BlockMeasured = c.Vambrace && !n.VambraceUsed || c.Legion && n.LegionIn <= 0;
        }
        s.CannotDraw |= c.NoExtraDraw;
        s.Charms = c;
        s.Count = n;
    }

    private static void Add(RelicModel relic, Charms c, ref Charms.Counters n, bool fighting)
    {
        switch (relic)
        {
            case OrnamentalFan: c.FanBlock += 4; break;
            case Kusarigama: c.KusarigamaDamage += 6; break;
            case Kunai: c.Kunai++; break;
            case Shuriken: c.Shuriken++; break;
            case LetterOpener: c.OpenerDamage += 5; break;
            case Nunchaku nunchaku: c.NunchakuEnergy++; n.AttackTally = nunchaku.AttacksPlayed; break;
            case PenNib nib: c.PenNib = true; n.NibTally = nib.AttacksPlayed; break;
            case TuningFork fork: c.ForkBlock += 7; n.SkillTally = fork.SkillsPlayed; break;
            case IronClub club: c.ClubDraw++; n.CardTally = club.CardsPlayed; break;
            case Permafrost: c.FirstPowerBlock += 7; break;
            case LostWisp: c.PowerDamage += 8; break;
            case GamePiece: c.PowerDraw++; break;
            case MummifiedHand: c.PowerEnergy++; break;
            case DaughterOfTheWind: c.AttackBlock++; break;
            case ForgottenSoul: c.ExhaustDamage++; break;
            case IntimidatingHelmet: c.HelmetBlock += 4; break;
            case GremlinHorn: c.KillEnergy++; c.KillDraw++; break;
            case RainbowRing: c.Rainbow = true; break;
            case VelvetChoker: c.MostCards = 6; break;
            case Vambrace vambrace: c.Vambrace = true; n.VambraceUsed = fighting && Traverse.Create(vambrace).Property("BlockGainedThisCombat").GetValue<bool>(); break;
            case PaelsLegion legion: c.Legion = true; n.LegionIn = fighting ? Traverse.Create(legion).Property("Cooldown").GetValue<int>() : 0; break;
            case Orichalcum: c.NoBlockBlock += 6; break;
            case FakeOrichalcum: c.NoBlockBlock += 3; break;
            case RippleBasin: c.NoAttackBlock += 4; break;
            case CloakClasp: c.HandBlock++; break;
            case ParryingShield: c.ShieldDamage += 6; break;
            case StoneCalendar: c.CalendarDamage += 52; break;
            case GoldPlatedCables: c.FirstOrbTwice = true; break;
            case ArtOfWar: c.IdleEnergy++; break;
            case PaelsTears: c.SavedEnergy += 2; break;
            case Pocketwatch: c.FewCardsDraw += 3; break;
            case IceCream: c.KeepEnergy = true; break;
            case RunicPyramid: c.KeepHand = true; break;
            case SturdyClamp: c.KeepBlock = 10; break;
            case TungstenRod: c.LessLoss++; break;
            case BeatingRemnant remnant: c.MostLoss = fighting ? 20 - (int)Traverse.Create(remnant).Field("_damageReceivedThisTurn").GetValue<decimal>() : 20; break;
            case HornCleat: c.Block2 += 14; break;
            case BoundPhylactery: c.FirstSummon += 1; c.TurnSummon += 1; break;
            case PhylacteryUnbound: c.FirstSummon += 5; c.TurnSummon += 2; break;
            case CaptainsWheel: c.Block3 += 18; break;
            case Candelabra: c.Energy2 += 2; break;
            case Chandelier: c.Energy3 += 3; break;
            case SparklingRouge: c.Strong3++; break;
            case HappyFlower flower: c.FlowerEnergy++; n.Flower = flower.TurnsSeen; break;
            case FakeHappyFlower flower: c.FakeFlowerEnergy++; n.FakeFlower = flower.TurnsSeen; break;
            case Pendulum pendulum: c.PendulumDraw++; n.Pendulum = pendulum.TurnsSeen; break;
            case PollinousCore pollen: c.PollenDraw += 2; n.Pollen = pollen.TurnsSeen; break;
            case Sai: c.Block += 7; break;
            case Fiddle: c.Draw += 2; c.NoExtraDraw = true; break;
            case PaelsBlood: c.Draw++; break;
            case Crossbow: c.Draw++; break;
            case MercuryHourglass: c.Damage += 3; break;
            case MrStruggles: c.TurnDamage = true; break;
            case Brimstone: c.Strength += 2; c.EnemyStrength++; break;
            case ToastyMittens: c.Strength++; break;
        }
    }
}
