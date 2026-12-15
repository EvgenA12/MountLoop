using Dalamud.Game.Addon.Lifecycle;
using Dalamud.Game.Addon.Lifecycle.AddonArgTypes;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Game.DutyState;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using System.Numerics;
using NativeObject = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;
using Actions = FFXIVClientStructs.FFXIV.Client.Game.ActionManager;

namespace MountLoop;

public sealed unsafe partial class Plugin
{
    CommenceOwner ConfirmOwner()
    {
        if (!Loaded("YesAlready")) return CommenceOwner.Local;
        try
        {
            // The handler can be registered while its configuration checkbox is off.
            if (!pi.GetIpcSubscriber<bool>("YesAlready.IsPluginEnabled").InvokeFunc() ||
                !pi.GetIpcSubscriber<string, bool>("YesAlready.IsBotherEnabled").InvokeFunc("ContentsFinderConfirm"))
                return CommenceOwner.Local;
        }
        catch (Exception ex) { log.Debug(ex, "Checking saved YesAlready settings instead"); }
        try
        {
            var path = Path.Combine(pi.ConfigFile.DirectoryName!, "YesAlready.json");
            return Cycle.ReadSettings(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            log.Debug(ex, "YesAlready settings unavailable");
            return CommenceOwner.Unknown;
        }
    }

    void BeforeConfirm(AddonEvent _, AddonArgs args)
    {
        // Snapshot before YesAlready's PostSetup can consume and disable one-time confirmation.
        if (phase is not (Phase.Waiting or Phase.Submitted or Phase.Accepted)) return;
        try
        {
            if (cycle.HasInvite && (phase == Phase.Accepted || departedSince.HasValue ||
                (cycle.ReadySince.HasValue && Now - cycle.ReadySince > 5000)))
            {
                cycle.ResetInvite(currentOnly);
                Set(Phase.Submitted, "Получено новое приглашение.");
            }
            departedSince = null;
            cycle.Owner = ConfirmOwner();
            log.Information($"Commence window phase={phase} owner={cycle.Owner} auto={cfg.AutoCommence}");
            next = 0;
        }
        catch (Exception ex) { log.Warning(ex, "Commence check"); cycle.Owner = CommenceOwner.Unknown; }
    }

    void RestartFight(IDutyStateEventArgs e)
    {
        if (phase != Phase.Fighting || e.ContentFinderCondition.RowId != trial.Duty || victory) return;
        cycle.Targeted = cycle.Pulled = cycle.InBattle = false;
        since = Now;
        rotationAttempts = 0;
    }

    bool IsBoss(IBattleNpc npc) => pi.GetIpcSubscriber<uint, bool>("BossMod.HasModuleByDataId").InvokeFunc(npc.BaseId);

    void CombatTick()
    {
        if (Now - since > 3600000) { Pause("Истекло время ожидания победы."); return; }
        if (!combat) Engage();
        if (Now >= checkCombat)
        {
            module = Module();
            if (cycle.AutoRotation && !Active())
            {
                if (rotationAttempts >= 3) { Pause("RSR не активирован. Проверьте ротацию."); return; }
                Rotation(1); rotationAttempts++;
            }
            else rotationAttempts = 0;
            checkCombat = Now + 5000;
        }

        if (!cfg.AutoPull) return;
        if (cycle.Pulled)
        {
            if (condition[ConditionFlag.InCombat]) { cycle.InBattle = true; status = "Бой начался."; }
            else if (Now - since > 90000 && !cycle.InBattle) Pause("Атака не привела к началу боя. Проверьте дистанцию.");
            return;
        }
        var me = objects.LocalPlayer!;
        var ui = UIState.Instance();
        if (ui == null || me.IsDead) return;
        if (condition[ConditionFlag.InCombat] || ui->WeaponState.AutoAttackState.IsAutoAttacking)
        {
            cycle.Pulled = true;
            cycle.InBattle = condition[ConditionFlag.InCombat];
            status = cycle.InBattle ? "Бой начался." : "Автоатака уже активна.";
            return;
        }
        if (Now - since > 90000) { Pause("Не удалось начать бой. Проверьте цель и доступность босса."); return; }
        if (!duty.IsDutyStarted || Now - since < 1200 || condition[ConditionFlag.Occupied] || condition[ConditionFlag.Casting]) return;

        // Sheet Action 7 = Attack. Filter untargetable actors, pets, allies and non-combat NPCs.
        var foes = objects.OfType<IBattleNpc>()
            .Where(n => n.BattleNpcKind == BattleNpcSubKind.Combatant && n.IsTargetable &&
                !n.IsDead && n.CurrentHp > 0 && n.MaxHp > 0 &&
                Actions.CanUseActionOnTarget(7, (NativeObject*)n.Address))
            .OrderByDescending(n => n.MaxHp).ThenBy(n => Vector3.DistanceSquared(n.Position, me.Position)).ToArray();
        var boss = foes.FirstOrDefault(IsBoss);
        if (boss == null && (foes.Length == 1 || (foes.Length > 1 && foes[0].MaxHp > foes[1].MaxHp)))
            boss = foes[0];
        if (boss == null) { status = "Ожидаю доступную цель босса."; return; }
        if (targets.Target?.GameObjectId != boss.GameObjectId)
        {
            if (!cycle.Targeted) { cycle.Targeted = true; targets.Target = boss; }
            status = "Ожидаю выбора цели " + boss.Name.TextValue;
            return;
        }
        if (!cycle.ClaimPull(condition[ConditionFlag.InCombat], ui->WeaponState.AutoAttackState.IsAutoAttacking, true)) return;
        if (condition[ConditionFlag.InCombat] || targets.Target?.GameObjectId != boss.GameObjectId) return;
        bool started = ui->WeaponState.AutoAttackState.Set(true);
        status = started ? "Автоатака включена. Ожидаю начала боя." : "Автоатака отклонена. Начните бой вручную.";
    }
}
