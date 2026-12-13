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
    long? needSent;

    string? TryNeed(Loot* loot, int slot)
    {
        if (!cfg.AutoNeed || Owners.Contains(player.ContentId) || awarded) return null;
        ref var item = ref loot->Items[slot];
        if (item.RollResult == RollResult.Needed) return "Need принят. Ожидаю раздачу.";
        if (item.RollResult != RollResult.UnAwarded || item.RollState == RollState.Rolled) return null;
        if (roll == null || item.RollState != RollState.UpToNeed)
            return "Авто-Need недоступен. Проверьте окно добычи.";
        if (needSent is long at)
            return Now - at < 4000 ? "Отправлен Need." : "Need не подтверждён. Проверьте бросок вручную.";
        if (Inventory.Instance()->GetEmptySlotsInBag() == 0) return "Освободите место в инвентаре.";
        if (slot >= 16 || !Progress.CanNeed(trial.Item, item.ItemId, cfg.AutoNeed, HaveItem(),
            item.RollState == RollState.UpToNeed, item.RollResult == RollResult.UnAwarded,
            needSent.HasValue, Inventory.Instance()->GetEmptySlotsInBag() > 0)) return null;
        needSent = Now;
        roll(loot, RollResult.Needed, (uint)slot);
        return "Отправлен Need на " + trial.Reward;
    }

    void Update(IFramework _)
    {
        if (!Running || Now < next) return;
        next = Now + 350;
        try { Tick(); } catch (Exception ex) { Fail(ex); }
    }
    void Tick()
    {
        if (condition[ConditionFlag.BetweenAreas] || condition[ConditionFlag.BetweenAreas51]) return;
        if (!player.IsLoaded || objects.LocalPlayer == null)
        {
            if (Now - since > 60000) Stop("Персонаж недоступен.");
            return;
        }
        if (condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78] ||
           condition[ConditionFlag.OccupiedInCutSceneEvent]) return;
        var elapsed = Now - since;
        if (phase == Phase.Leaving)
        {
            if (!Bound && elapsed > 2500)
            {
                SyncSelf();
                if (Progress.Complete(team, Owners)) Stop("Все получили маунта. Фарм завершён.");
                else Wait();
            }
            else if (elapsed > 60000) Stop("Не удалось выйти из задания.");
            return;
        }
        if (Bound)
        {
            if (phase == Phase.Waiting) { Stop("Вход без проверки приглашения."); return; }
            uint id = duty.ContentFinderCondition.RowId;
            if (id == 0 && phase is Phase.Accepted or Phase.Submitted && elapsed < 60000) return;
            if (id != trial.Duty) { Stop("Другое задание. Автоматизация отключена."); return; }
            if (phase == Phase.Looting) { LootTick(); return; }
            if (phase != Phase.Fighting)
            {
                sawLoot = manualClear = uncertain = dropSeen = awarded = false; emptySince = nextInteract = 0;
                Set(Phase.Fighting, "В бою");
                Engage();
            }
            else if (Now >= checkCombat)
            {
                module = Module();
                if (!Active()) Rotation(1);
                checkCombat = Now + 5000;
            }
            return;
        }
        if (phase is Phase.Fighting or Phase.Looting) { Stop("Задание покинуто вручную."); return; }
        if (!Progress.Same(team, Members()) || party.IsAlliance || IsLeader() != leader)
        {
            if (phase != Phase.Waiting || elapsed > 10000) Stop("Состав группы или лидер изменился.");
            return;
        }
        if (Progress.Complete(team, Owners)) { Stop("Все получили маунта."); return; }
        if (phase == Phase.Waiting && Inventory.Instance()->GetEmptySlotsInBag() == 0)
        { Stop("Инвентарь заполнен."); return; }
        var finder = ContentsFinder.Instance();
        ref var q = ref finder->QueueInfo;
        if (q.QueueState == QueueState.Ready && phase != Phase.Accepted)
        {
            if (q.PoppedQueueEntry.Id != trial.Duty || q.PoppedQueueEntry.ContentType != ContentsType.Regular ||
               !q.PoppedContentIsUnrestrictedParty || q.PoppedContentIsLevelSync ||
               q.PoppedContentIsMinimalIL || q.PoppedContentIsExplorerMode || q.PoppedContentIsSilenceEcho)
            { Stop("Запрос не совпадает с выбранным боем или режимом."); return; }
            var addon = gui.GetAddonByName<AddonContentsFinderConfirm>("ContentsFinderConfirm");
            if (addon == null || !addon->IsVisible || !addon->IsFullyLoaded() ||
               addon->CommenceButton == null || !addon->CommenceButton->IsEnabled) return;
            AtkValue value = default;
            value.SetInt(8);
            Set(Phase.Accepted, "Подтверждение входа…");
            addon->FireCallback(1, &value, true);
            return;
        }
        if (phase is Phase.Accepted or Phase.Submitted)
        {
            if (elapsed > 90000 || (q.QueueState == QueueState.None && elapsed > 15000))
                Stop("Вход не состоялся. Проверьте очередь и готовность группы.");
            return;
        }
        if (!leader || elapsed < 8000 || q.QueueState != QueueState.None || condition[ConditionFlag.InDutyQueue] ||
           condition[ConditionFlag.InCombat] || condition[ConditionFlag.Occupied] || condition[ConditionFlag.Casting]) return;
        if (finder->IsMinimalIL || finder->IsExplorerMode || finder->IsSilenceEcho || (int)finder->LootRules != 0)
        { Stop("Отключите дополнительные ограничения и выберите обычный лут."); return; }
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
        if (phase != Phase.Fighting || e.ContentFinderCondition.RowId != trial.Duty) return;
        runs++;
        needSent = null;
        Set(Phase.Looting, "Ожидаю сундук и раздачу добычи.");
        Disengage();
    }
    void OnLog(ILogMessage entry)
    {
        if (phase is not (Phase.Fighting or Phase.Looting)) return;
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
        if (phase is not (Phase.Looting or Phase.Fighting) || !uncertain || awarded ||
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
    void LootTick()
    {
        if (!Owners.Contains(player.ContentId) && HaveItem()) awarded = true;
        SyncSelf();
        var chest = objects.Where(o => o.ObjectKind == ObjectKind.Treasure && o.IsTargetable)
            .OrderBy(o => Vector3.DistanceSquared(o.Position, objects.LocalPlayer!.Position)).FirstOrDefault();
        bool pending = false;
        var loot = Loot.Instance();
        if (loot == null) { emptySince = 0; return; }
        string? needStatus = null;
        for (var slot = 0; slot < loot->Items.Length; slot++)
        {
            ref var item = ref loot->Items[slot];
            if (item.ItemId == 0 || item.ItemId == uint.MaxValue || item.ItemCount == 0) continue;
            if (item.ItemId == trial.Item)
            {
                dropSeen = true;
                needStatus = TryNeed(loot, slot);
            }
            if (item.Time > 0 || item.RollResult == RollResult.UnAwarded) pending = true;
        }
        if (pending)
        {
            sawLoot = true; emptySince = 0;
            status = needStatus ?? "Ожидаю раздачу. Проверьте оставшиеся предметы.";
            HaltWalk();
            return;
        }
        if (chest != null && !manualClear)
        {
            emptySince = 0;
            status = "Ожидаю открытия сундука.";
            if (!leader || Now < nextInteract) return;
            nextInteract = Now + 2500;
            var dist = Vector3.Distance(chest.Position, objects.LocalPlayer!.Position);
            if (dist < 3.3f)
            {
                HaltWalk();
                TargetSystem.Instance()->InteractWithObject((NativeObject*)chest.Address, false);
                sawLoot = true;
            }
            else if (cfg.Walk && Loaded("vnavmesh") && !moving &&
                pi.GetIpcSubscriber<bool>("vnavmesh.Nav.IsReady").InvokeFunc() &&
                !pi.GetIpcSubscriber<bool>("vnavmesh.Path.IsRunning").InvokeFunc())
                moving = pi.GetIpcSubscriber<Vector3, bool, bool>("vnavmesh.SimpleMove.PathfindAndMoveTo").InvokeFunc(chest.Position, false);
            return;
        }
        HaltWalk();
        if ((uncertain || dropSeen) && !awarded && !manualClear) { status = "Получатель не определён. Сверьте отметки и подтвердите раздачу."; return; }
        if (!sawLoot && !manualClear && !Progress.Complete(team, Owners))
        { status = "Не вижу лут. Проверьте сундук и подтвердите раздачу."; return; }
        if (emptySince == 0) emptySince = Now;
        status = "Проверяю завершение раздачи…";
        if (Now - emptySince < 6000 || Now - since < 10000 || condition[ConditionFlag.InCombat] ||
            !EventFramework.CanLeaveCurrentContent()) return;
        Set(Phase.Leaving, "Выход из задания…");
        EventFramework.LeaveCurrentContent(false);
    }
}




