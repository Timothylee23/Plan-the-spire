using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.AutoSlay;
using MegaCrit.Sts2.Core.AutoSlay.Handlers.Rooms;
using MegaCrit.Sts2.Core.AutoSlay.Handlers.Screens;
using MegaCrit.Sts2.Core.AutoSlay.Helpers;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Settings;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Nodes.Screens;
using SpireCoach.Combat;

namespace SpireCoach.SelfPlay;

// Development tool: plays one run with the game's AutoSlay driver, but fights, drafts, rests and
// walks the map the way the coach says, without AutoSlay's cheats. Start the game with
//   --coach-selfplay=coach|random  --coach-char=IRONCLAD  --coach-seed=ABC  --coach-log=<file>
// "random" plays random cards and picks instead, as a baseline.
[ModInitializer(nameof(Initialize))]
public static class SelfPlay
{
    public static bool Active { get; private set; }
    public static bool FollowCoach { get; private set; }
    private static string _character = "IRONCLAD", _seed = "COACH1", _log = "", _shots = "";
    private static bool _started, _dread;
    private static int _ascension;
    private static int _shotCount;

    public static void Initialize()
    {
        string? mode = Arg("coach-selfplay");
        if (mode == null)
        {
            return;
        }
        Active = true;
        FollowCoach = mode != "random";
        _character = Arg("coach-char") ?? _character;
        _seed = Arg("coach-seed") ?? _seed;
        _log = Arg("coach-log") ?? "";
        _dread = Arg("coach-ascension") == "dread";
        _ = int.TryParse(Arg("coach-ascension"), out _ascension);
        _shots = Arg("coach-shots") ?? "";
        if (Arg("coach-cardtest") is { } weight)
        {
            CardTest.Weight = float.Parse(weight, System.Globalization.CultureInfo.InvariantCulture);
        }
        // For A/B tests of the same seeds: switch off a change.
        Advisors.EnergyFloors = Arg("coach-noenergy") == null;
        Advisors.ShopSpending = Arg("coach-oldshop") == null;
        Deck.MorePowers = Arg("coach-oldscaling") == null;
        Advisors.FollowStrongSkips = Arg("coach-oldskips") == null;
        if (Arg("coach-ms") is { } ms)
        {
            Planner.TimeLimitMs = int.Parse(ms);
        }
        if (Arg("coach-finalprice") is { } final)
        {
            Planner.FinalPrice = float.Parse(final, System.Globalization.CultureInfo.InvariantCulture);
        }
        if (Arg("coach-hpprice") is { } price)
        {
            Planner.Normal.Hp = Planner.AtBoss.Hp = float.Parse(price, System.Globalization.CultureInfo.InvariantCulture);
        }
        new Harmony("SpireCoachSelfPlay").PatchAll(Assembly.GetExecutingAssembly());
    }

    private static string? Arg(string name) =>
        OS.GetCmdlineArgs().FirstOrDefault(a => a.StartsWith($"--{name}="))?[(name.Length + 3)..];

    public static void Log(string text)
    {
        if (_log.Length > 0)
        {
            File.AppendAllText(_log, text + "\n");
        }
    }

    // Saves what's on screen (only with --coach-shots=<folder>).
    public static void Shot(string name)
    {
        if (_shots.Length > 0 && _shotCount++ < 60)
        {
            ((SceneTree)Godot.Engine.GetMainLoop()).Root.GetTexture().GetImage().SavePng(Path.Combine(_shots, $"{_shotCount:00}-{name}.png"));
        }
    }

    public static void Start()
    {
        if (!_started)
        {
            _started = true;
            new AutoSlayer().Start(_seed, _dread ? "dread" : null);
        }
    }

    public static Player Me => LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState())!;

    // The control the coach marked as its first choice on the current screen.
    public static T? Pick<T>() where T : Control => Coach.GetAdvice()?.Badges.Where(b => b.Color == Advisors.Best).Select(b => b.Anchor).OfType<T>().FirstOrDefault();

    [HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
    private static class StartPatch
    {
        private static void Postfix() => Callable.From(Start).CallDeferred();
    }

    [HarmonyPatch(typeof(PrefsSave), nameof(PrefsSave.FastMode), MethodType.Setter)]
    private static class SpeedPatch
    {
        private static void Prefix(ref FastModeType value) => value = _shots.Length > 0 ? FastModeType.Fast : FastModeType.Instant;
    }

    // Bot runs must not end up in the developer's statistics.
    [HarmonyPatch(typeof(PrefsSave), nameof(PrefsSave.UploadData), MethodType.Getter)]
    private static class NoUploadPatch
    {
        private static void Postfix(ref bool __result) => __result = false;
    }

    // Anyone on high Ascension has unlocked everything, including Neow.
    [HarmonyPatch(typeof(AutoSlayUnlocks), nameof(AutoSlayUnlocks.Apply))]
    private static class UnlockPatch
    {
        private static void Postfix(ProgressState progress)
        {
            // New players meet the bosses in a fixed order until they have seen them all.
            foreach (EncounterModel encounter in ModelDb.AllEncounters)
            {
                progress.GetOrCreateEncounterStats(encounter.Id);
            }
            foreach (string epoch in MegaCrit.Sts2.Core.Timeline.EpochModel.AllEpochIds)
            {
                progress.ObtainEpochOverride(epoch, MegaCrit.Sts2.Core.Saves.EpochState.Revealed);
            }
        }
    }

    [HarmonyPatch]
    private static class CharacterPatch
    {
        private static MethodBase TargetMethod() =>
            AccessTools.Method(AccessTools.TypeByName("MegaCrit.Sts2.Core.AutoSlay.Launchers.ModeScreen"), "SelectRandomCharacterAsync");

        private static bool Prefix(Control screen, CancellationToken ct, ref Task __result)
        {
            foreach (NCharacterSelectButton b in UiHelper.FindAll<NCharacterSelectButton>(screen))
            {
                b.UnlockIfPossible();
                if (b.Character?.Id.Entry == _character)
                {
                    b.Select();
                }
            }
            if (_ascension > 0 && Traverse.Create(screen).Field("_lobby").GetValue() is StartRunLobby lobby)
            {
                SaveManager.Instance.Progress.GetOrCreateCharacterStats(lobby.Players[0].character.Id).MaxAscension = _ascension;
                Traverse.Create(lobby).Property("MaxAscension").SetValue(_ascension);
                Traverse.Create(lobby).Property("Ascension").SetValue(_ascension);
            }
            __result = Task.Delay(200, ct);
            return false;
        }
    }

    // ---- Exams ---------------------------------------------------------------------------------

    // --coach-exam=<file>: gives the player the inventory in the file and fights its final bosses, to judge the fighting
    // apart from the deck building. The file is {"bosses": ["QUEEN_BOSS", ...], "player": <a player as in a save file>}.
    [HarmonyPatch(typeof(AutoSlayer), "HandleRoomAsync")]
    private static class ExamPatch
    {
        private static bool Prefix(CancellationToken ct, ref Task __result)
        {
            if (Arg("coach-exam") is not { } file)
            {
                return true;
            }
            __result = Exam(file, ct);
            return false;
        }
    }

    private static async Task Exam(string file, CancellationToken ct)
    {
        try
        {
            using System.Text.Json.JsonDocument exam = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            await WaitHelper.Until(() => NEventRoom.Instance != null, ct, TimeSpan.FromSeconds(28), "The run did not start");
            await Task.Delay(1500, ct);
            Player me = Me;
            MegaCrit.Sts2.Core.Saves.Runs.SerializablePlayer player = System.Text.Json.JsonSerializer.Deserialize(exam.RootElement.GetProperty("player").GetRawText(), MegaCrit.Sts2.Core.Saves.JsonSerializationUtility.GetTypeInfo<MegaCrit.Sts2.Core.Saves.Runs.SerializablePlayer>())!;
            MegaCrit.Sts2.Core.Saves.Runs.SerializablePlayer own = me.ToSerializable();
            player.NetId = own.NetId;
            player.Rng = own.Rng;
            player.Odds = own.Odds;
            player.RelicGrabBag = own.RelicGrabBag;
            player.ExtraFields = own.ExtraFields;
            player.UnlockState = own.UnlockState;
            ((RunState)me.RunState).CurrentActIndex = 2;
            me.SyncWithSerializedPlayer(player);
            foreach (System.Text.Json.JsonElement boss in exam.RootElement.GetProperty("bosses").EnumerateArray())
            {
                EncounterModel encounter = ModelDb.AllEncounters.First(e => e.Id.Entry == boss.GetString());
                SnapshotBuilder.BossAhead = boss.GetString() == exam.RootElement.GetProperty("bosses")[0].GetString();
                await RunManager.Instance.EnterRoomDebug(encounter.RoomType, model: encounter.ToMutable(), showTransition: false);
                await Fight(new Rng(1), ct);
                Log($"EXAM won {boss.GetString()} with {me.Creature.CurrentHp}/{me.Creature.MaxHp}");
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log($"EXAM failed {e}");
        }
        ((SceneTree)Godot.Engine.GetMainLoop()).Quit();
        await Task.Delay(-1, ct);
    }

    // ---- Fights --------------------------------------------------------------------------------

    [HarmonyPatch(typeof(CombatRoomHandler), "PlayCombatAsync")]
    private static class CombatPatch
    {
        private static bool Prefix(Rng random, CancellationToken ct, ref Task __result)
        {
            __result = Fight(random, ct);
            return false;
        }
    }

    private static async Task Fight(Rng random, CancellationToken ct)
    {
        await WaitHelper.Until(() => CombatManager.Instance.IsInProgress, ct, TimeSpan.FromSeconds(15), "Combat not started");
        Player me = Me;
        int startHp = me.Creature.CurrentHp;
        int floor = me.RunState.TotalFloor;
        string foes = string.Join("+", me.Creature.CombatState!.Enemies.Select(e => e.Monster!.Id.Entry));
        if (FollowCoach && me.RunState.CurrentRoom?.RoomType == MegaCrit.Sts2.Core.Rooms.RoomType.Boss)
        {
            Think();
            CardTest.BossOdds(me);
            Think();
            Log($"ODDS {CardTest.BossOdds(me):0.00} {foes}");
        }
        else if (FollowCoach && me.RunState.CurrentRoom?.RoomType == MegaCrit.Sts2.Core.Rooms.RoomType.Elite)
        {
            Think();
            CardTest.Dangers(me);
            Think();
            Log($"DANGER {CardTest.Dangers(me)?[1]:0.00} {foes}");
        }
        if (FollowCoach && _log.Length > 0 && me.RunState.CurrentRoom?.RoomType is MegaCrit.Sts2.Core.Rooms.RoomType.Elite or MegaCrit.Sts2.Core.Rooms.RoomType.Boss)
        {
            // For tools/Arena, which replays these fights without the game.
            (Snapshot snapshot, List<Playable> cards) = CardTest.Practice(me);
            File.WriteAllText($"{_log[..^4]}-{floor}.deck.json", System.Text.Json.JsonSerializer.Serialize(new { Me = snapshot, Deck = cards }, new System.Text.Json.JsonSerializerOptions { IncludeFields = true }));
        }
        int lastTurn = 0;
        while (CombatManager.Instance.IsInProgress && lastTurn < 60)
        {
            bool ready() => me.PlayerCombatState is { Phase: PlayerTurnPhase.Play } s && s.TurnNumber > lastTurn && !Busy(me);
            await WaitHelper.Until(() => ready() || !CombatManager.Instance.IsInProgress || me.Creature.IsDead, ct, TimeSpan.FromSeconds(28), "No playable turn");
            if (!CombatManager.Instance.IsInProgress || me.Creature.IsDead)
            {
                break;
            }
            lastTurn = me.PlayerCombatState!.TurnNumber;
            Watchdog.Current?.Reset($"Turn {lastTurn}");
            int predicted = await Turn(me, random, ct, lastTurn);
            if (!CombatManager.Instance.IsInProgress || me.Creature.IsDead)
            {
                break;
            }
            int before = me.Creature.CurrentHp;
            int turn = lastTurn;
            if (me.PlayerCombatState is { Phase: PlayerTurnPhase.Play } && me.PlayerCombatState.TurnNumber == turn)
            {
                PlayerCmd.EndTurn(me, canBackOut: false);
            }
            await WaitHelper.Until(() => !CombatManager.Instance.IsInProgress || me.Creature.IsDead || me.PlayerCombatState is { Phase: PlayerTurnPhase.Play } s && s.TurnNumber > turn,
                ct, TimeSpan.FromSeconds(28), "Enemy turn did not finish");
            if (predicted >= 0 && CombatManager.Instance.IsInProgress)
            {
                Log($"LOSS predicted={predicted} actual={before - me.Creature.CurrentHp} foes={foes}");
            }
        }
        await WaitHelper.Until(() => !CombatManager.Instance.IsInProgress, ct, TimeSpan.FromSeconds(28), "Combat did not end");
        Log($"FIGHT floor={floor} hp={startHp}->{me.Creature.CurrentHp}/{me.Creature.MaxHp} turns={lastTurn} {foes}");
        if (me.Creature.IsDead)
        {
            Log($"DEAD floor={floor}");
            ((SceneTree)Godot.Engine.GetMainLoop()).Quit();
            await Task.Delay(-1, ct);
        }
    }

    // Waits for the coach's practice fights, telling the game's watchdog that the bot isn't stuck.
    private static void Think()
    {
        for (int i = 0; i < 40 && CardTest.Running; i++)
        {
            Watchdog.Current?.Reset("Coach thinking");
            CardTest.Wait(2000);
        }
        Watchdog.Current?.Reset("Coach done");
    }

    private static bool Busy(Player me) =>
        CombatManager.Instance.IsExecutingCardOrPotionEffect(me) || !RunManager.Instance.ActionQueueSet.IsEmpty;

    // Plays one turn. Returns the HP loss the coach expects from the enemy turn, or -1.
    private static async Task<int> Turn(Player me, Rng random, CancellationToken ct, int turn)
    {
        for (int played = 0; played < 40; played++)
        {
            await WaitHelper.Until(() => !Busy(me) || !CombatManager.Instance.IsInProgress, ct, TimeSpan.FromSeconds(28), "Card effect did not finish");
            if (!CombatManager.Instance.IsInProgress || me.Creature.IsDead || me.PlayerCombatState is not { Phase: PlayerTurnPhase.Play } state || state.TurnNumber != turn)
            {
                return -1;
            }
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            SnapshotBuilder.Result at = SnapshotBuilder.Build(me)!;
            double read = clock.Elapsed.TotalMilliseconds;
            Plan plan = await Task.Run(() => Planner.Solve(at.Snapshot), ct);
            Log($"TIME read={read:0.0} plan={clock.Elapsed.TotalMilliseconds - read:0} rounds={Planner.LastRounds}");
            if (played == 0)
            {
                Log($"PLAN t{turn} e{at.Snapshot.Energy} hp{at.Snapshot.Hp}: {string.Join(", ", plan.Steps.Select(s => s.Card.Name))} | deal {plan.DamageDealt} lose {plan.HpLoss}/{plan.HpLossIfNothing}{(plan.Lethal ? " LETHAL" : "")}");
                if (_shots.Length > 0)
                {
                    await Task.Delay(900, ct);
                    Shot("combat");
                }
            }
            Playable? move;
            int target;
            if (FollowCoach)
            {
                move = plan.Steps.FirstOrDefault()?.Card;
                target = plan.Steps.FirstOrDefault()?.Target ?? -1;
            }
            else
            {
                List<Playable> options = at.Snapshot.Cards.Where(c => at.Cards[c.Slot]?.CanPlay() ?? false).ToList();
                move = options.Count == 0 ? null : random.NextItem(options);
                target = move is { NeedsTarget: true } ? random.NextInt(0, at.Enemies.Count) : -1;
            }
            if (move == null)
            {
                return plan.HpLossIfNothing;
            }
            Creature? foe = target >= 0 ? at.Enemies[target] : null;
            CardModel? card = at.Cards[move.Slot];
            int hpBefore = at.Enemies.Sum(e => e.CurrentHp + e.Block);
            if (card == null)
            {
                PotionModel? potion = me.Potions.FirstOrDefault(p => p.GetType().Name == move.Id);
                Log($"POTION {move.Name}");
                potion?.EnqueueManualUse(foe);
            }
            else if (!card.TryManualPlay(foe))
            {
                Log($"REFUSED {move.Name}");
                return -1;
            }
            await Task.Delay(60, ct);
            await WaitHelper.Until(() => !Busy(me) || !CombatManager.Instance.IsInProgress, ct, TimeSpan.FromSeconds(28), "Card did not finish");
            if (card != null && target >= 0 && CombatManager.Instance.IsInProgress)
            {
                int dealt = hpBefore - at.Enemies.Sum(e => e.CurrentHp + e.Block);
                float expected = move.Effects.Where(e => e.Kind == Fx.Damage && e.Scope == Scope.Target)
                    .Sum(e => (at.Snapshot.Enemies[target] is { Slippery: > 0 } ? 1 : at.Snapshot.Enemies[target].HitCap is > 0 and var cap ? Math.Min(cap, e.PerEnemy![target]) : e.PerEnemy![target]) * (e.HitsAreX ? at.Snapshot.Energy : e.Hits));
                if (foe is { IsAlive: true } && expected > 0 && move.Id != "Dismantle")
                {
                    Log($"DMG {(Math.Abs(dealt - expected) < 0.5f ? "ok" : "off")} {move.Id} expected={expected} actual={dealt}");
                }
            }
        }
        return -1;
    }

    // ---- Everything else -------------------------------------------------------------------------

    [HarmonyPatch(typeof(CardRewardScreenHandler), nameof(CardRewardScreenHandler.HandleAsync))]
    private static class RewardPatch
    {
        private static bool Prefix(CancellationToken ct, ref Task __result)
        {
            if (!FollowCoach)
            {
                return true;
            }
            __result = Draft(ct);
            return false;
        }
    }

    // AutoSlay's own version forgets what it tried once a card screen opens, so it would reopen a
    // skipped card reward forever.
    [HarmonyPatch(typeof(RewardsScreenHandler), nameof(RewardsScreenHandler.HandleAsync))]
    private static class RewardsPatch
    {
        private static bool Prefix(CancellationToken ct, ref Task __result)
        {
            __result = TakeRewards(ct);
            return false;
        }
    }

    private static readonly HashSet<Reward> Tried = new();

    private static async Task TakeRewards(CancellationToken ct)
    {
        NRewardsScreen screen = AutoSlayer.GetCurrentScreen<NRewardsScreen>();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            bool space = LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState())?.HasOpenPotionSlots ?? false;
            NRewardButton? button = UiHelper.FindAll<NRewardButton>(screen).FirstOrDefault(b => b.IsEnabled && b.Reward != null && !Tried.Contains(b.Reward) && (b.Reward is not PotionReward || space));
            if (button == null)
            {
                break;
            }
            Tried.Add(button.Reward!);
            await UiHelper.Click(button);
            await Task.Delay(500, ct);
            if (NOverlayStack.Instance?.Peek() is { } top && top != screen)
            {
                return;
            }
        }
        if (UiHelper.FindFirst<NProceedButton>(screen) is { } proceed)
        {
            await UiHelper.Click(proceed);
            await WaitHelper.Until(() => !GodotObject.IsInstanceValid(screen) || NOverlayStack.Instance?.Peek() != screen || (NMapScreen.Instance?.IsOpen ?? false), ct, TimeSpan.FromSeconds(10), "Rewards screen did not close");
        }
    }

    private static async Task Draft(CancellationToken ct)
    {
        NCardRewardSelectionScreen screen = AutoSlayer.GetCurrentScreen<NCardRewardSelectionScreen>();
        await Task.Delay(_shots.Length > 0 ? 1300 : 400, ct);
        Coach.GetAdvice();
        await WaitHelper.Until(() => !CardTest.Running, ct, TimeSpan.FromSeconds(20), "Card test did not finish");
        Advice? advice = Coach.GetAdvice();
        Log("DRAFT " + string.Join(" / ", advice?.Lines ?? []));
        Shot("reward");
        NCardHolder? pick = Pick<NCardHolder>();
        if (pick != null)
        {
            pick.EmitSignal(NCardHolder.SignalName.Pressed, pick);
        }
        else
        {
            await UiHelper.Click(UiHelper.FindAll<NCardRewardAlternativeButton>(screen).First());
        }
        await WaitHelper.Until(() => !GodotObject.IsInstanceValid(screen) || !screen.IsVisibleInTree(), ct, TimeSpan.FromSeconds(10), "Card reward screen did not close");
    }

    [HarmonyPatch(typeof(MapScreenHandler), "SelectNextRoom")]
    private static class MapPatch
    {
        private static void Postfix(ref NMapPoint? __result)
        {
            if (!FollowCoach || __result == null)
            {
                return;
            }
            for (int i = 0; i < 3; i++)
            {
                Coach.GetAdvice();
                Think();
            }
            NMapPoint? pick = Pick<NMapPoint>();
            if (pick is { IsEnabled: true })
            {
                Log("MAP " + string.Join(" / ", Coach.GetAdvice()!.Lines));
                Shot("map");
                __result = pick;
            }
        }
    }

    [HarmonyPatch(typeof(UiHelper), nameof(UiHelper.Click))]
    private static class RestPatch
    {
        private static void Prefix(ref NClickableControl button)
        {
            if (FollowCoach && button is NRestSiteButton)
            {
                for (int i = 0; i < 3; i++) // one test can lead to the next
                {
                    Coach.GetAdvice();
                    Think();
                }
            }
            if (FollowCoach && button is NRestSiteButton && Pick<NRestSiteButton>() is { } pick)
            {
                Log("REST " + string.Join(" / ", Coach.GetAdvice()!.Lines));
                Shot("rest");
                button = pick;
            }
            else if (FollowCoach && button is NEventOptionButton { Option.IsProceed: false } && Pick<NEventOptionButton>() is { Option.IsProceed: false } option)
            {
                Log($"EVENT {option.Event.Id.Entry}: {option.Option.Title.GetFormattedText()} | offered " + string.Join(" / ", Advisors.FindAll<NEventOptionButton>(option.GetTree().Root).Where(b => b.IsVisibleInTree() && b.Option is { IsLocked: false }).Select(b => b.Option.Title.GetFormattedText())));
                button = option;
            }
            else if (FollowCoach && NOverlayStack.Instance?.Peek() is NChooseARelicSelection && Pick<NRelic>() is { } relic)
            {
                Node? holder = relic;
                while (holder != null && holder is not NClickableControl)
                {
                    holder = holder.GetParent();
                }
                if (holder is NClickableControl click)
                {
                    Log("RELIC " + relic.Model?.Title.GetFormattedText());
                    button = click;
                }
            }
        }
    }

    // AutoSlay buys random things until it is broke. Buy what the coach marks instead.
    [HarmonyPatch(typeof(ShopRoomHandler), nameof(ShopRoomHandler.HandleAsync))]
    private static class ShopPatch
    {
        private static bool Prefix(CancellationToken ct, Func<Task, CancellationToken, Task> ____drainOverlayScreensUntil, ref Task __result)
        {
            if (!FollowCoach)
            {
                return true;
            }
            __result = Shop(____drainOverlayScreensUntil, ct);
            return false;
        }
    }

    private static async Task Shop(Func<Task, CancellationToken, Task> drain, CancellationToken ct)
    {
        await WaitHelper.Until(() => NMerchantRoom.Instance?.Visible ?? false, ct, null, "Merchant room not found");
        NMerchantRoom room = NMerchantRoom.Instance!;
        while (Me.Potions.FirstOrDefault(p => p.GetType().Name == "FoulPotion" && !p.IsQueued) is { } foul)
        {
            int before = Me.Gold;
            foul.EnqueueManualUse(null);
            await Task.Delay(1500, ct);
            Log($"FOUL gold {before}->{Me.Gold}");
            if (Me.Gold == before)
            {
                break;
            }
        }
        room.OpenInventory();
        for (int i = 0; i < 12; i++)
        {
            await Task.Delay(400, ct);
            for (int test = 0; test < 3; test++)
            {
                Coach.GetAdvice(); // starts the card tests one after the other
                Think();
            }
            if (Pick<NMerchantSlot>() is not { } slot)
            {
                break;
            }
            int gold = Me.Gold;
            Log($"BUY {Coach.GetAdvice()!.Lines.First(l => l.StartsWith('1'))}");
            await drain(slot.Entry.OnTryPurchaseUnsynchronized(room.Inventory.Inventory), ct);
            if (Me.Gold == gold)
            {
                break;
            }
        }
        if (UiHelper.FindFirst<NBackButton>(room) is { } back)
        {
            await UiHelper.Click(back);
            await Task.Delay(300, ct);
        }
        await UiHelper.Click(room.ProceedButton);
    }

    // AutoSlay answers "choose a card" prompts itself, at random. Answer them like the coach.
    private static string _prompt = "";

    // AutoSlay gives a shop two minutes; the coach's card tests between purchases can take longer under load.
    [HarmonyPatch(typeof(ShopRoomHandler), nameof(ShopRoomHandler.Timeout), MethodType.Getter)]
    private static class ShopTimePatch
    {
        private static void Postfix(ref TimeSpan __result) => __result = TimeSpan.FromMinutes(10);
    }

    // A whole run gets 25 minutes; with the coach thinking on a busy machine, good runs need longer.
    [HarmonyPatch(typeof(WaitHelper), nameof(WaitHelper.WithTimeout))]
    private static class RunTimePatch
    {
        private static void Prefix(ref TimeSpan timeout)
        {
            if (timeout == AutoSlayConfig.runTimeout)
            {
                timeout = TimeSpan.FromHours(3);
            }
        }
    }

    [HarmonyPatch]
    private static class PromptPatch
    {
        private static IEnumerable<MethodBase> TargetMethods() =>
            AccessTools.GetDeclaredMethods(typeof(CardSelectCmd)).Where(m => m.GetParameters().Any(p => p.ParameterType == typeof(CardSelectorPrefs)));

        private static void Prefix(object[] __args) => _prompt = __args.OfType<CardSelectorPrefs>().First().Prompt.LocEntryKey;
    }

    [HarmonyPatch(typeof(AutoSlayCardSelector), nameof(AutoSlayCardSelector.GetSelectedCards))]
    private static class ChoicePatch
    {
        private static bool Prefix(IEnumerable<CardModel> options, int minSelect, int maxSelect, ref Task<IEnumerable<CardModel>> __result)
        {
            List<CardModel> all = options.ToList();
            if (!FollowCoach || all.Count == 0)
            {
                return true;
            }
            string prompt = _prompt;
            _prompt = "";
            CardChoice.Rank(prompt, all, Me);
            Think();
            List<CardModel> picked = CardChoice.Rank(prompt, all, Me).Take(Math.Clamp(1, minSelect, Math.Max(1, maxSelect))).ToList();
            Log($"CHOICE [{prompt}] {string.Join(", ", picked.Select(c => c.Title))} from {string.Join(", ", all.Select(c => c.Title).Distinct())}");
            __result = Task.FromResult<IEnumerable<CardModel>>(picked);
            return false;
        }
    }

    // Note other advice without acting on it, so every advisor gets exercised.
    [HarmonyPatch(typeof(CoachUi), nameof(CoachUi.Show))]
    private static class NotePatch
    {
        private static string _last = "";

        private static void Prefix(Advice? advice)
        {
            string text = advice == null ? "" : advice.Title + ": " + string.Join(" / ", advice.Lines);
            if (advice != null && text != _last && advice.Title is "Shop" or "Event" or "Choose a relic" or "Upgrade a card" or "Remove a card" or "Transform a card")
            {
                Log("NOTE " + text);
                Callable.From(() => Shot("other")).CallDeferred();
            }
            _last = text;
        }
    }
}
