using Godot;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Runs;
using SpireCoach.Combat;

namespace SpireCoach;

// Watches what's on screen a few times per second and decides which advice to show.
public static class Coach
{
    private const double PollSeconds = 0.2;

    private static double _wait;
    private static string _lastError = "";

    // Combat planning runs in the background; the result is shown only if the fight hasn't changed since.
    private static string _planKey = "";
    private static Task<Plan>? _planning;
    private static SnapshotBuilder.Result? _planFor;

    // The finished plan for the current position, or null while there is none. Used by the test bot.
    public static (Plan Plan, SnapshotBuilder.Result For)? CurrentPlan =>
        _planning is { IsCompletedSuccessfully: true } && _planFor != null ? (_planning.Result, _planFor) : null;

    public static void Tick(double delta)
    {
        CoachUi.FollowAnchors();
        _wait -= delta;
        if (_wait > 0)
        {
            return;
        }
        _wait = PollSeconds;
        try
        {
            CoachUi.Show(CoachUi.Visible ? GetAdvice() : null);
        }
        catch (Exception e)
        {
            // Advice is optional: never let it break the game. Log each distinct problem once.
            CoachUi.Show(null);
            if (e.ToString() != _lastError)
            {
                _lastError = e.ToString();
                MainFile.Logger.Error("Advice failed: " + e);
            }
        }
    }

    public static Advice? GetAdvice()
    {
        RunState? run = RunManager.Instance.DebugOnlyGetState();
        if (run == null || NRun.Instance == null || run.IsGameOver)
        {
            return null;
        }
        Player? me = LocalContext.GetMe(run);
        if (me == null || me.Creature.IsDead)
        {
            return null;
        }
        if (NMapScreen.Instance is { IsOpen: true } map)
        {
            return map.IsTraveling ? null : Advisors.Map(map, me);
        }
        switch (NOverlayStack.Instance?.Peek())
        {
            case NCardRewardSelectionScreen reward:
                return Advisors.CardReward(reward, me, canSkip: true);
            case NChooseACardSelectionScreen choose:
                return Advisors.CardReward(choose, me, canSkip: false);
            case NCardGridSelectionScreen grid:
                return Advisors.DeckSelection(grid, me);
            case NChooseARelicSelection relics:
                return Advisors.Relics(relics, me);
            case not null:
                return null;
        }
        if (CombatManager.Instance.IsInProgress)
        {
            return CombatAdvice(me);
        }
        NRun ui = NRun.Instance;
        if (ui.MerchantRoom is { } shop)
        {
            return shop.Inventory is { IsOpen: true } inventory ? Advisors.Shop(inventory, me) : null;
        }
        if (ui.RestSiteRoom is { } rest)
        {
            return Advisors.RestSite(rest, me);
        }
        if (ui.EventRoom is { } room)
        {
            return Advisors.Event(room, me);
        }
        return ui.TreasureRoom is { } treasure ? Advisors.Relics(treasure, me) : null;
    }

    // ---- Combat --------------------------------------------------------------------------------

    private static Advice? CombatAdvice(Player me)
    {
        PlayerCombatState? state = me.PlayerCombatState;
        if (state == null || state.Phase != PlayerTurnPhase.Play || CombatManager.Instance.IsOverOrEnding)
        {
            return null;
        }
        NPlayerHand? hand = NPlayerHand.Instance;
        if (hand is { IsInCardSelection: true })
        {
            return HandSelection(hand, me);
        }
        if (CombatManager.Instance.IsExecutingCardOrPotionEffect(me) || CombatManager.Instance.IsPlayerReadyToEndTurn(me))
        {
            return null;
        }
        string key = PositionKey(me, state);
        if (key != _planKey && _planning is { IsCompleted: false })
        {
            // In co-op the board changes all the time: finish one calculation before starting the next.
            return new Advice { Title = "Thinking..." };
        }
        if (key != _planKey)
        {
            _planKey = key;
            _planFor = SnapshotBuilder.Build(me);
            Snapshot? snapshot = _planFor?.Snapshot;
            _planning = snapshot == null ? null : Task.Run(() => Planner.Solve(snapshot));
        }
        if (_planning is { IsFaulted: true })
        {
            throw _planning.Exception!.GetBaseException();
        }
        return CurrentPlan is { } current ? Explain(current.Plan, current.For, hand) : new Advice { Title = "Thinking..." };
    }

    // Changes whenever anything the planner looks at changes.
    private static string PositionKey(Player me, PlayerCombatState state)
    {
        System.Text.StringBuilder key = new();
        key.Append(state.TurnNumber).Append('|').Append(state.Energy).Append('|').Append(state.Stars).Append('|').Append(state.OrbQueue.Orbs.Count);
        foreach (CardModel c in state.Hand.Cards)
        {
            key.Append('|').Append(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(c)).Append(':').Append(c.EnergyCost.GetAmountToSpend()).Append(':').Append(c.CurrentUpgradeLevel);
        }
        foreach (Creature c in me.Creature.CombatState!.Creatures)
        {
            key.Append('|').Append(c.CurrentHp).Append(',').Append(c.Block).Append(',').Append(c.Monster?.NextMove.Id);
            foreach (PowerModel p in c.Powers)
            {
                key.Append(',').Append(p.Id.Entry).Append(p.Amount);
            }
        }
        foreach (PotionModel p in me.Potions)
        {
            key.Append('|').Append(p.Id.Entry);
        }
        return key.ToString();
    }

    private static Advice Explain(Plan plan, SnapshotBuilder.Result at, NPlayerHand? hand)
    {
        Advice a = new();
        Snapshot s = at.Snapshot;
        a.Title = plan.Lethal ? "LETHAL - you can win now!" : plan.Dies ? "DANGER - you may die this turn" : "Best play";
        if (plan.Steps.Count == 0)
        {
            a.Say("[color=#7cfc7c]End your turn[/color]");
        }
        if (s.Sandpit is > 0 and <= 2)
        {
            a.Say($"[color=#ff8a7a]Sandpit: {s.Sandpit} turn{(s.Sandpit == 1 ? "" : "s")} until you're eaten. Frantic Escape buys time.[/color]");
        }
        foreach (Combat.Enemy e in s.Enemies.Where(e => e.Eruption > 0 && e.Hp < e.MaxHp / 2))
        {
            a.Say($"[color=#ff8a7a]{Advisors.Escape(e.Name)} explodes for {e.Eruption} the turn after it dies. Keep enough HP and Block.[/color]");
        }
        int step = 1;
        foreach (Step move in plan.Steps)
        {
            string target = move.Target >= 0 && s.Enemies.Count > 1 ? $" > {TargetName(s, move.Target)}" : "";
            string potion = move.Card.Kind == CardKind.Potion ? "Potion: " : "";
            a.Say($"{step}. [color=#7cfc7c]{Advisors.Escape(potion + move.Card.Name)}[/color]{Advisors.Escape(target)}");
            CardModel? card = at.Cards[move.Card.Slot];
            NCardHolder? holder = card == null ? null : hand?.GetCardHolder(card);
            if (holder != null)
            {
                a.Badges.Add(new Badge(holder, step.ToString(), step == 1 ? Advisors.Best : Advisors.Fine, new Vector2(0, -190)));
            }
            step++;
        }
        if (!plan.Lethal)
        {
            string hp = plan.HpLoss <= 0 ? "[color=#7cfc7c]no HP lost[/color]" : $"[color=#ff8a7a]lose {plan.HpLoss} HP[/color]";
            string saved = plan.HpLossIfNothing > plan.HpLoss ? $" [color=#b9b3a4](instead of {plan.HpLossIfNothing})[/color]" : "";
            a.Say($"Deal {plan.DamageDealt}, incoming {plan.Incoming}: {hp}{saved}");
            if (plan.Kills.Count > 0)
            {
                a.Say("Kills " + Advisors.Escape(string.Join(", ", plan.Kills)));
            }
        }
        if (plan.DrawsCards)
        {
            a.Say("[color=#b9b3a4]Updates after you draw.[/color]");
        }
        return a;
    }

    private static string TargetName(Snapshot s, int index)
    {
        string name = s.Enemies[index].Name;
        if (s.Enemies.Count(e => e.Name == name) < 2)
        {
            return name;
        }
        // Same-named enemies: tell them apart by position, then HP.
        return $"{name} #{s.Enemies.Take(index + 1).Count(e => e.Name == name)} ({s.Enemies[index].Hp} HP)";
    }

    // "Choose a card in your hand to ..." during a fight.
    private static Advice? HandSelection(NPlayerHand hand, Player me)
    {
        string prompt = HarmonyLib.Traverse.Create(hand).Field("_prefs").GetValue() is CardSelectorPrefs prefs ? prefs.Prompt?.LocEntryKey ?? "" : "";
        Dictionary<CardModel, NHandCardHolder> holders = hand.ActiveHolders.Where(h => h.CardModel != null).DistinctBy(h => h.CardModel).ToDictionary(h => h.CardModel!, h => (NHandCardHolder)h);
        if (holders.Count == 0)
        {
            return null;
        }
        NHandCardHolder pick = holders[CardChoice.Rank(prompt, holders.Keys, me)[0]];
        Advice a = new() { Title = CardChoice.Verb(prompt) };
        a.Say($"Choose [color=#7cfc7c]{Advisors.Escape(pick.CardModel!.Title)}[/color]");
        a.Badges.Add(new Badge(pick, "THIS", Advisors.Best, new Vector2(0, -190)));
        return a;
    }
}
