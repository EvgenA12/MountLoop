using Treasure = FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using Inventory = FFXIVClientStructs.FFXIV.Client.Game.InventoryManager;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.DutyState;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using System.Numerics;
using QueueState = FFXIVClientStructs.FFXIV.Client.Enums.ContentsFinderQueueState;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace MountLoop;

public sealed unsafe partial class Plugin
{
    // Client loot action, 16 slots. Check the following instruction as well to disambiguate the two copies.
    static readonly string NeedSignature = "41 83 F8 10 0F 83 9B 00 00 00 48 89 5C 24 08 48 89 74 24 10 57 48 81 EC 80 0F 00 00 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 70 0F 00 00 48 8B F1 41 8B D8 48 8B 0D ?? ?? ?? ?? 8B FA E8 ?? ?? ?? ?? 4C 6B CB 44 45 33 C0 " + string.Concat(Enumerable.Repeat("?? ", 103)) + "89 91 50 04";
    readonly delegate* unmanaged<Loot*, RollResult, uint, void> roll;
    void Pause(string reason)
    {
        log.Warning($"Pause phase={phase} duty={trial.Duty} owner={cycle.Owner} sent={cycle.Commenced} reason={reason}");
        if (phase != Phase.Paused) beforePause = phase;
        Set(Phase.Paused, reason);
        Disengage(); HaltWalk();
        open = true;
        chat.Print("[MountLoop] Пауза. " + reason);
    }

    void Resume()
    {
        if (phase != Phase.Paused || !player.IsLoaded || player.ContentId != self) return;
        try
        {
            if (!Bound && AtCommence() && beforePause is (Phase.Waiting or Phase.Submitted or Phase.Accepted))
            {
                if (!Progress.Same(team, Members()) || party.IsAlliance || IsLeader() != leader)
                { status = "Восстановите состав и лидера или запустите фарм заново."; return; }
                var finder = ContentsFinder.Instance();
                if (finder == null || !ValidInvite(finder))
                { status = "Проверьте параметры приглашения."; return; }
                if (cycle.Commenced && beforePause != Phase.Accepted && finder->QueueInfo.QueueState == QueueState.Ready)
                { status = "Commence уже отправлен. Подтвердите вручную."; return; }
                cycle.ResetInvite(currentOnly);
                cycle.Owner = ConfirmOwner();
                cycle.ReadySince = Now;
                blockedSince = departedSince = mismatchedSince = null;
                next = 0;
                Set(Phase.Submitted, "Повторно проверяю приглашение.");
                return;
            }
            if (Bound)
            {
                if (duty.ContentFinderCondition.RowId != trial.Duty ||
                    beforePause is not (Phase.Fighting or Phase.Looting or Phase.Leaving))
                { status = "Выйдите из задания перед продолжением."; return; }
                if (victory)
                {
                    cycle.Interactions.Clear();
                    nextInteract = 0;
                    Set(Phase.Looting, "Повторно проверяю раздачу.");
                }
                else Set(Phase.Fighting, "Возобновляю бой.");
            }
            else
            {
                if (currentOnly) { Stop("Текущий Duty завершён."); return; }
                if (condition[ConditionFlag.InDutyQueue] || ContentsFinder.Instance()->QueueInfo.QueueState != QueueState.None)
                { status = "Дождитесь окончания текущей очереди."; return; }
                if (!Progress.Same(team, Members()) || party.IsAlliance || IsLeader() != leader)
                { status = "Восстановите состав и лидера или запустите фарм заново."; return; }
                queueFailures = 0;
                Wait();
            }
            blockedSince = departedSince = null;
        }
        catch (Exception ex) { Fail(ex); }
    }

    uint clearedDuty;
    static bool PendingLoot()
    {
        var loot = Loot.Instance();
        if (loot != null)
            foreach (var entry in loot->Items)
                if (entry.ItemId is not (0 or uint.MaxValue) && entry.RollResult == RollResult.UnAwarded) return true;
        return false;
    }

    static bool ValidInvite(ContentsFinder* finder)
    {
        ref var q = ref finder->QueueInfo;
        return q.PoppedQueueEntry.ContentType == ContentsType.Regular && q.PoppedQueueEntry.Id != 0 &&
            q.PoppedContentIsUnrestrictedParty && !q.PoppedContentIsLevelSync && (int)q.PoppedContentLootRule == 0 &&
            !q.PoppedContentIsMinimalIL && !q.PoppedContentIsExplorerMode && !q.PoppedContentIsSilenceEcho;
    }

    static uint SingleQueuedDuty(ContentsFinder* finder)
    {
        ref var q = ref finder->QueueInfo;
        uint queued = 0;
        foreach (var entry in q.QueuedEntries)
        {
            if (entry.ContentType == ContentsType.None || entry.Id == 0) continue;
            if (entry.ContentType != ContentsType.Regular || queued != 0) { queued = 0; break; }
            queued = entry.Id;
        }
        return queued;
    }

    long nextRestore, nextObservation;
    void Update(IFramework _)
    {
        if (clearedDuty != 0 && !Bound) clearedDuty = 0;
        if (!Running && (movementStarted || previousMovement.HasValue) && !Bound && Now >= nextRestore)
        {
            nextRestore = Now + 2000;
            Disengage();
        }
        if (!Running)
        {
            if (Now < nextObservation) return;
            nextObservation = Now + 350;
            try { ObserveLeader(); }
            catch (Exception ex) { nextObservation = Now + 5000; log.Warning(ex, "Reading party duty"); }
            return;
        }
        if (phase == Phase.Paused || Now < next) return;
        next = Now + 350;
        try { Tick(); } catch (Exception ex) { Fail(ex); }
    }

    uint observedDuty;
    ulong observedPlayer;

    void ObserveLeader()
    {
        if (!player.IsLoaded || player.ContentId == 0 || party.Length < 2 || party.IsAlliance ||
            condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]) return;
        var index = (int)party.PartyLeaderIndex;
        if (index < 0 || index >= party.Length || party[index] is not { } owner ||
            owner.ContentId == 0 || owner.ContentId == player.ContentId) return;
        uint id = 0;
        if (Bound) id = duty.ContentFinderCondition.RowId;
        else
        {
            var finder = ContentsFinder.Instance();
            if (finder == null) return;
            ref var q = ref finder->QueueInfo;
            if (q.QueueState == QueueState.Queued) id = SingleQueuedDuty(finder);
            else if (q.QueueState is QueueState.Ready or QueueState.Accepted &&
                q.PoppedQueueEntry.ContentType == ContentsType.Regular) id = q.PoppedQueueEntry.Id;
        }
        if (id == 0) { observedDuty = 0; return; }
        if (id == observedDuty && observedPlayer == player.ContentId && trial.Duty == id && cfg.Duty == id) return;
        if (trials.Find(t => t.Duty == id) is not { } selected) return;
        FollowTrial(selected);
        observedDuty = id;
        observedPlayer = player.ContentId;
    }

    void FollowTrial(Trial selected, bool remember = true)
    {
        trial = selected;
        trialTerritory = territories[trial.Duty];
        if (remember && cfg.Duty != selected.Duty)
        {
            cfg.Duty = selected.Duty;
            Save();
        }
        SyncSelf(refresh: true);
    }

    void Tick()
    {
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51] ||
            !player.IsLoaded || objects.LocalPlayer == null || condition[ConditionFlag.WatchingCutscene] ||
            condition[ConditionFlag.WatchingCutscene78] || condition[ConditionFlag.OccupiedInCutSceneEvent])
        {
            blockedSince ??= Now;
            if (Now - blockedSince > 300000) Pause("Долгая загрузка или кат-сцена. Продолжите после перехода.");
            return;
        }
        blockedSince = null;
        if (player.ContentId != self) { Pause("Сменился персонаж."); return; }
        var elapsed = Now - since;
        if (checkingRotation)
        {
            if (Active())
            {
                if (elapsed >= 3000) Pause("RSR остался включён. Проверьте режим RSR.");
                return;
            }
            checkingRotation = false;
        }
        if (phase is Phase.Fighting or Phase.Looting or Phase.Leaving)
        {
            if (!Bound)
            {
                if (!Cycle.StableExit(false, Now, ref departedSince)) return;
                Disengage(); HaltWalk();
                if (!Owners.Contains(self) && HaveItem()) awarded = true;
                SyncSelf();
                if (currentOnly) { Stop("Текущий Duty завершён."); return; }
                if (Progress.Complete(team, Owners)) { Stop("Все получили маунта."); return; }
                if (victory && (dropSeen || uncertain) && !awarded && !manualClear)
                { Pause("Сверьте отметки получения маунта и нажмите «Продолжить»."); return; }
                Wait();
                status = "Выход подтверждён. Жду готовности группы к следующему заходу.";
                return;
            }
            Cycle.StableExit(true, Now, ref departedSince);
            if (phase == Phase.Leaving)
            {
                if (elapsed > 30000) Pause("Выход не подтвердился. Проверьте состояние Duty.");
                return;
            }
        }

        if (Bound && !(phase is Phase.Waiting or Phase.Submitted && AtCommence() && duty.ContentFinderCondition.RowId == 0))
        {
            var id = duty.ContentFinderCondition.RowId;
            if (id == 0)
            {
                mismatchedSince ??= Now;
                if (Now - mismatchedSince > 30000) Pause("Не удалось определить Duty.");
                return;
            }
            mismatchedSince = null;
            if (!leader && phase is (Phase.Waiting or Phase.Submitted) && cycle.ConfirmedDuty == null &&
                cycle.ResolveTrial(trials, trial, false, id) is { } entered)
                FollowTrial(entered);
            if (id != trial.Duty) { Pause("Вход в другое задание."); return; }
            if (phase == Phase.Looting) { LootTick(); return; }
            if (phase != Phase.Fighting)
            {
                if (phase == Phase.Waiting && !cycle.Commenced && cycle.ReadySince == null && cycle.Owner != CommenceOwner.YesAlready)
                { Pause("Вход без проверенной заявки."); return; }
                queueFailures = 0;
                sawLoot = manualClear = uncertain = dropSeen = awarded = victory = false;
                nextInteract = 0;
                Set(Phase.Fighting, "Ожидаю начала боя.");
            }
            CombatTick();
            return;
        }

        if (!Progress.Same(team, Members()) || party.IsAlliance || IsLeader() != leader)
        {
            mismatchedSince ??= Now;
            status = "Ожидаю исходный состав группы.";
            if (Now - mismatchedSince > 30000) Pause("Состав или лидер изменился.");
            return;
        }
        mismatchedSince = null;
        if (!currentOnly && !GearRun && leader && Progress.Complete(team, Owners)) { Stop("Все получили маунта."); return; }
        var finder = ContentsFinder.Instance();
        if (finder == null) { if (elapsed > 30000) Pause("Duty Finder недоступен."); return; }
        ref var q = ref finder->QueueInfo;

        // The party can wait indefinitely before its leader registers.
        // InDutyQueue can arrive before QueueState and the list of duties.
        bool queuePending = q.QueueState is not (QueueState.Ready or QueueState.Accepted) &&
            (q.QueueState != QueueState.None || condition[ConditionFlag.InDutyQueue]);
        bool queueTimedOut = cycle.QueueTimedOut(Now, queuePending);
        if (q.QueueState == QueueState.Queued && cycle.HasInvite)
        {
            cycle.ResetInvite(currentOnly);
            departedSince = null;
            Set(Phase.Submitted, "Группа снова в очереди. Ожидаю новое приглашение.");
            return;
        }
        if (q.QueueState is QueueState.Ready or QueueState.Accepted)
        {
            if (q.QueueState == QueueState.Ready && (phase == Phase.Accepted || departedSince.HasValue))
            {
                cycle.ResetInvite(currentOnly);
                Set(Phase.Submitted, "Проверяю повторное приглашение.");
                elapsed = 0;
            }
            departedSince = null;
            if (phase == Phase.Accepted)
            {
                if (elapsed > 60000) Pause("Не удалось подтвердить переход в Duty.");
                return;
            }
            if (q.PoppedQueueEntry.Id == 0 || q.PoppedQueueEntry.ContentType == ContentsType.None)
            {
                cycle.ReadySince ??= Now;
                if (Now - cycle.ReadySince > 10000) Pause("Нет данных о приглашении.");
                return;
            }
            var selected = cycle.ResolveTrial(trials, trial, leader, q.PoppedQueueEntry.Id);
            bool valid = ValidInvite(finder);
            if (cycle.StableMismatch(Now, !valid || selected == null))
            {
                log.Warning($"Invite id={q.PoppedQueueEntry.Id} type={q.PoppedQueueEntry.ContentType} unrestricted={q.PoppedContentIsUnrestrictedParty} sync={q.PoppedContentIsLevelSync} loot={q.PoppedContentLootRule} minIL={q.PoppedContentIsMinimalIL} explorer={q.PoppedContentIsExplorerMode} noEcho={q.PoppedContentIsSilenceEcho}");
                Pause(!valid ? "Проверьте Unrestricted Party, синхронизацию и правила задания." : "Бой не поддерживается или приглашение изменилось.");
                return;
            }
            if (!valid || selected == null) { status = "Уточняю параметры приглашения."; return; }
            if (!leader && cycle.ConfirmedDuty == null)
            {
                FollowTrial(selected);
                cycle.ConfirmedDuty = selected.Duty;
                if (!GearRun && Progress.Complete(team, Owners)) { Stop("Все получили маунта."); return; }
            }
            if (q.QueueState == QueueState.Accepted)
            {
                cycle.Commenced = true;
                Set(Phase.Accepted, "Вход подтверждён.");
                return;
            }
            if (cycle.Owner == CommenceOwner.Unknown || (cycle.ReadySince == null && cycle.Owner == CommenceOwner.Local))
                cycle.Owner = ConfirmOwner();
            cycle.ReadySince ??= Now;
            if (Now - cycle.ReadySince > 50000) { status = "Подтвердите вход вручную или дождитесь следующего приглашения."; return; }
            if (cycle.Commenced) { status = "Commence отправлен. Ожидаю подтверждения."; return; }
            if (!cfg.AutoCommence || cycle.Owner != CommenceOwner.Local)
            {
                status = cfg.AutoCommence && cycle.Owner == CommenceOwner.YesAlready ?
                    "Commence передан YesAlready." : "Подтвердите вход вручную. Проверьте YesAlready.";
                return;
            }
            var addon = gui.GetAddonByName<AddonContentsFinderConfirm>("ContentsFinderConfirm");
            if (addon == null || !addon->IsVisible || !addon->IsFullyLoaded() || addon->CommenceButton == null ||
                !addon->CommenceButton->IsEnabled || Now - cycle.ReadySince < 1200)
            { status = "Ожидаю доступную кнопку Commence."; return; }
            cycle.Owner = ConfirmOwner();
            if (!cycle.ClaimCommence(Now, q.QueueState == QueueState.Ready)) return;
            AtkValue value = default;
            value.SetInt(8);
            log.Information($"Sending Commence duty={trial.Duty} state={q.QueueState}");
            addon->FireCallback(1, &value, true);
            return;
        }
        if (q.QueueState == QueueState.Queued && (phase == Phase.Waiting || (!leader && phase == Phase.Submitted)))
        {
            var queued = SingleQueuedDuty(finder);
            if (queued != 0 && (phase == Phase.Waiting || queued != trial.Duty) &&
                cycle.ResolveTrial(trials, trial, leader, queued) is { } queuedTrial)
            {
                if (!leader) FollowTrial(queuedTrial);
                Set(Phase.Submitted, "Ожидаю готовности задания.");
                return;
            }
        }
        if (q.QueueState == QueueState.None && !condition[ConditionFlag.InDutyQueue] &&
            (cycle.ReadySince.HasValue || phase is Phase.Accepted or Phase.Submitted))
        {
            departedSince ??= Now;
            if (Now - departedSince < 15000) return;
            if (currentOnly) { Stop("Приглашение завершилось без входа."); return; }
            if (++queueFailures >= 3) Pause("Три неудачных входа. Проверьте группу и штрафы.");
            else Wait();
            return;
        }
        departedSince = null;
        if (phase is Phase.Accepted or Phase.Submitted || q.QueueState != QueueState.None || condition[ConditionFlag.InDutyQueue])
        {
            if (queueTimedOut) Pause("Очередь не завершилась за 3 минуты после регистрации.");
            else if (queuePending) status = "Группа зарегистрирована. Ожидаю Commence.";
            return;
        }
        if (!leader) { status = "Ожидаю приглашения лидера."; return; }
        if (elapsed < 8000) return;
        if (Inventory.Instance()->GetEmptySlotsInBag() == 0) { Pause("Инвентарь заполнен."); return; }
        if (condition[ConditionFlag.InCombat] || condition[ConditionFlag.Occupied] || condition[ConditionFlag.Casting] ||
            party.Any(m => m.Territory.RowId == trialTerritory))
        { if (elapsed > 120000) Pause("Группа ещё не готова к регистрации."); return; }
        if (finder->IsMinimalIL || finder->IsExplorerMode || finder->IsSilenceEcho || (int)finder->LootRules != 0)
        { Pause("Отключите дополнительные ограничения и выберите обычный лут."); return; }
        if (!changedFinder)
        {
            priorUnsynced = finder->IsUnrestrictedParty;
            priorSync = finder->IsLevelSync;
            changedFinder = true;
        }
        finder->IsUnrestrictedParty = true;
        finder->IsLevelSync = false;
        uint* entries = stackalloc uint[5] { trial.Duty, 0, 0, 0, 0 };
        Set(Phase.Submitted, "Заявка отправлена…");
        q.QueueDuties(entries, 1);
    }

    void Cleared(IDutyStateEventArgs e)
    {
        clearedDuty = e.ContentFinderCondition.RowId;
        if (victory || e.ContentFinderCondition.RowId != trial.Duty ||
            (phase != Phase.Fighting && !(phase == Phase.Paused && beforePause == Phase.Fighting) &&
             !(Bound && phase is Phase.Accepted or Phase.Submitted))) return;
        runs++;
        victory = true;
        if (phase == Phase.Paused) { beforePause = Phase.Looting; return; }
        Set(Phase.Looting, "Ожидаю сундук и раздачу добычи.");
        Disengage();
    }
    void OnLog(ILogMessage entry)
    {
        if (phase is not (Phase.Fighting or Phase.Looting or Phase.Leaving) && !(phase == Phase.Paused && victory && Bound)) return;
        if (entry.LogMessageId is not (750 or 751 or 1232 or 1233 or 1259 or 1606 or 1607 or 2071 or 2072 or 4440 or 9927)) return;
        if (!entry.TryGetIntParameter(0, out int id) || id != trial.Item) return;
        try
        {
            sawLoot = true;
            var source = entry.SourceEntity;
            var winner = source == null ? null : Progress.Winner(team, source.Name.ExtractText(), source.HomeWorldId);
            if (winner == null) { uncertain = true; return; }
            awarded = true;
            if (Owners.Add(winner.Id)) Save();
            chat.Print($"[MountLoop] {winner.Name} получил(а) {trial.Reward}.");
        }
        catch (Exception ex) { uncertain = true; log.Error(ex, "Loot tracking"); }
    }
    // A linked recipient is useful when the structured notification omitted the world.
    void OnChat(IHandleableChatMessage message)
    {
        if (phase is not (Phase.Looting or Phase.Fighting or Phase.Leaving) || !uncertain || awarded ||
           message.LogKind != Dalamud.Game.Text.XivChatType.LootNotice) return;
        try
        {
            var payloads = message.Message.Payloads;
            if (!payloads.OfType<ItemPayload>().Any(i => i.ItemId == trial.Item)) return;
            var links = payloads.OfType<PlayerPayload>().ToArray();
            if (links.Length != 1) return;
            var winner = Progress.Winner(team, links[0].PlayerName, links[0].World.RowId);
            if (winner == null) return;
            awarded = true;
            if (Owners.Add(winner.Id)) Save();
        }
        catch (Exception ex) { log.Error(ex, "Linked loot message"); }
    }
    string? RollOnce(Loot* loot, int slot)
    {
        ref var item = ref loot->Items[slot];
        var key = new LootKey(item.ChestObjectId, item.ChestItemIndex, item.ItemId);
        if (item.RollResult != RollResult.UnAwarded || item.RollState is RollState.Rolled or RollState.Unavailable) return null;
        uint id = item.ItemId % 1000000;
        bool target = id == trial.Item;
        bool owned = target && (Owners.Contains(self) || HaveItem());
        bool isMount = target;
        if (!target)
        {
            var row = gameData.GetExcelSheet<Lumina.Excel.Sheets.Item>().GetRowOrDefault(id);
            if (row == null) return "Неизвестный предмет. Бросьте вручную.";
            owned = row.Value.IsUnique && Inventory.Instance()->GetInventoryItemCount(id) > 0;
            if (row.Value.ItemAction.ValueNullable is { } action && action.Action.RowId == 1322)
            {
                isMount = true;
                owned = PlayerState.Instance()->IsMountUnlocked(action.Data[0]) ||
                    Inventory.Instance()->GetInventoryItemCount(id) > 0;
            }
        }
        var choice = Cycle.Decide(trial.Item, id, owned, cfg.AutoNeed, cfg.OtherLoot ?? Choice.None,
            item.RollState == RollState.UpToNeed && item.LootMode == LootMode.Normal,
            item.RollState is RollState.UpToNeed or RollState.UpToGreed or RollState.UpToPass,
            item.RollResult == RollResult.UnAwarded, false, Inventory.Instance()->GetEmptySlotsInBag() > 0,
            item.RollState is RollState.UpToNeed or RollState.UpToGreed, isMount);
        if (choice == Choice.None || roll == null || slot >= 16)
            return "Нужен ручной бросок. Проверьте варианты броска и место в сумке.";
        if (item.ItemId != key.Item || item.ChestObjectId != key.Chest || item.ChestItemIndex != key.Index ||
            item.RollResult != RollResult.UnAwarded) return null;
        bool passOnly = !isMount && (owned || item.RollState == RollState.UpToPass);
        if (!cycle.ClaimRoll(key, choice, Now, passOnly, out var expired))
            return expired ? "Нет подтверждения броска. Проверьте окно добычи." : "Ожидаю подтверждения броска.";
        log.Debug($"Loot item={id} state={item.RollState} owned={owned} mount={isMount} choice={choice}");
        var result = choice switch
        {
            Choice.Need => RollResult.Needed,
            Choice.Greed => RollResult.Greeded,
            _ => RollResult.Passed
        };
        roll(loot, result, (uint)slot);
        if (choice == Choice.Greed) return "Отправлен Greed.";
        if (choice == Choice.Need) return target ? "Отправлен Need на " + trial.Reward : "Отправлен Need.";
        return "Отправлен Pass.";
    }

    bool OthersLeft()
    {
        if (team.Length < 2 || party.IsAlliance) return false;
        if (party.Length == 0) return true;
        return party.Any(m => m.ContentId == self) && party.All(m => m.ContentId == self ||
            (m.ContentId != 0 && m.Territory.RowId != 0 && m.Territory.RowId != client.TerritoryType && m.GameObject == null));
    }

    void LootTick()
    {
        if (Now - since > 420000) { Pause("Раздача или сундук не завершились. Проверьте лут и продолжите."); return; }
        if (!Owners.Contains(self) && HaveItem()) awarded = true;
        SyncSelf();
        var loot = Loot.Instance();
        if (loot == null) { cycle.EmptyFrom = null; return; }
        bool pending = false;
        string? message = null;
        int sentBefore = cycle.RollCount;
        for (var slot = 0; slot < loot->Items.Length; slot++)
        {
            ref var item = ref loot->Items[slot];
            if (item.ItemId is 0 or uint.MaxValue) continue;
            sawLoot = true;
            if (item.ChestObjectId != 0) cycle.Opened.Add(item.ChestObjectId);
            if (item.ItemId == trial.Item) dropSeen = true;
            // A local Need/Pass is not a distribution result. Wait for the live entry to clear.
            if (Cycle.Distributed(item.RollResult == RollResult.Awarded, item.Time)) continue;
            pending = true;
            if (item.ItemCount == 0 || cycle.RollCount != sentBefore) continue;
            var info = RollOnce(loot, slot);
            if (info != null) message = info;
        }
        if (pending)
        {
            cycle.EmptyFrom = null;
            status = message ?? "Ожидаю завершения раздачи у всей группы.";
            HaltWalk();
            return;
        }

        bool present = false, unopened = false;
        Dalamud.Game.ClientState.Objects.Types.IGameObject? chest = null;
        foreach (var obj in objects.Where(o => o.ObjectKind == ObjectKind.Treasure))
        {
            var state = ((Treasure*)obj.Address)->State;
            if (state == Treasure.TreasureState.FadedOut) continue;
            present = true;
            if (state is Treasure.TreasureState.Opened or Treasure.TreasureState.FadingOut)
            {
                cycle.Opened.Add(obj.EntityId);
                sawLoot = true;
                continue;
            }
            if (cycle.Opened.Contains(obj.EntityId) && state is not (Treasure.TreasureState.Opening or Treasure.TreasureState.Unopened)) continue;
            unopened = true;
            if (state == Treasure.TreasureState.Unopened && obj.IsTargetable &&
                (chest == null || Vector3.DistanceSquared(obj.Position, objects.LocalPlayer!.Position) <
                    Vector3.DistanceSquared(chest.Position, objects.LocalPlayer.Position))) chest = obj;
        }
        if (unopened)
        {
            cycle.EmptyFrom = null;
            status = "Ожидаю открытия сундука.";
            if (!leader || chest == null) { HaltWalk(); return; }
            if (Now < nextInteract) return;
            nextInteract = Now + 2500;
            var dist = Vector3.Distance(chest.Position, objects.LocalPlayer!.Position);
            if (dist < 3.3f)
            {
                HaltWalk();
                cycle.Interactions.TryGetValue(chest.EntityId, out var last);
                if (last.Attempts >= 3) { Pause("Не удалось открыть сундук. Откройте вручную и продолжите."); return; }
                if (last.Attempts > 0 && Now - last.At < 5000) return;
                cycle.Interactions[chest.EntityId] = (Now, last.Attempts + 1);
                TargetSystem.Instance()->InteractWithObject((NativeObject*)chest.Address, false);
            }
            else if (cfg.Walk && Loaded("vnavmesh"))
            {
                if (pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning").InvokeFunc()) return;
                moving = false;
                if (pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc())
                    moving = pi.GetIpcSubscriber<Vector3, bool, bool>("vnavmesh.SimpleMove.PathfindAndMoveTo").InvokeFunc(chest.Position, false);
            }
            return;
        }

        HaltWalk();
        bool othersLeft = OthersLeft();
        bool evidence = sawLoot || manualClear || (cycle.Interactions.Count > 0 && !present) || othersLeft;
        status = !evidence ? "Проверяю появление сундука и лута." :
            present && !othersLeft ? "Раздача завершена. Ожидаю исчезновения сундука или выхода остальных." : "Проверяю завершение раздачи.";
        if (!cycle.CanExit(Now, pending, evidence, unopened, present, othersLeft) ||
            condition[ConditionFlag.InCombat] || !EventFramework.CanLeaveCurrentContent()) return;
        Set(Phase.Leaving, "Выход из задания…");
        EventFramework.LeaveCurrentContent(false);
    }
}
