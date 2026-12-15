using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace MountLoop;

public sealed unsafe partial class Plugin
{
    bool previewing;
    long nextOwnership;
    uint checkedItem;
    ulong checkedPlayer;
    static string LootName(Choice choice) => choice == Choice.None ? "Вручную" : choice.ToString();

    void Draw()
    {
        if (!open) return;
        ImGui.SetNextWindowSize(new Vector2(570, 570), ImGuiCond.FirstUseEver);
        var shown = ImGui.Begin("MountLoop  /  Extreme", ref open);
        try
        {
            if (!shown) return;
            var actual = !Running && Bound ? CurrentTrial() : null;
            if (!Running && !Bound && previewing)
            {
                trial = trials.Find(t => t.Duty == cfg.Duty) ?? trials.First();
                previewing = false;
            }
            if (actual != null) { trial = actual; previewing = true; }
            if (!Bound && (Running ? !leader : !IsLeader()))
                ImGui.TextWrapped("Бой выбирается автоматически по заявке лидера. Отметки относятся к показанному бою.");
            ImGui.BeginDisabled(Running || actual != null);
            ImGui.SetNextItemWidth(-1);
            if (ImGui.BeginCombo("##trial", trial.Name))
            {
                foreach (var t in trials)
                    if (ImGui.Selectable(t.Name, t == trial))
                    {
                        trial = t; cfg.Duty = t.Duty; Save();
                        status = "Проверьте отметки перед запуском.";
                    }
                ImGui.EndCombo();
            }
            ImGui.EndDisabled();
            ImGui.BeginDisabled(Running);
            ImGui.TextUnformatted(trial.Reward + (Bound ? "" : "   /   Unrestricted Party"));
            if (ImGui.Checkbox("Подходить к сундуку через vnavmesh (лидер)", ref cfg.Walk)) Save();
            ImGui.EndDisabled();
            if (ImGui.Checkbox("Маунт — Need, если нет, и Pass, если уже есть", ref cfg.AutoNeed)) Save();
            ImGui.SetNextItemWidth(165);
            if (ImGui.BeginCombo("Остальная добыча", LootName(cfg.OtherLoot ?? Choice.None)))
            {
                foreach (var mode in new[] { Choice.Pass, Choice.Greed, Choice.Need, Choice.None })
                    if (ImGui.Selectable(LootName(mode), cfg.OtherLoot == mode))
                    { cfg.OtherLoot = mode; Save(); }
                ImGui.EndCombo();
            }
            if (cfg.OtherLoot == Choice.Need) ImGui.TextWrapped("Если Need недоступен, используется Greed. Если доступен только Pass, он выбирается автоматически.");
            else if (cfg.OtherLoot == Choice.Greed) ImGui.TextWrapped("Если доступен только Pass, он выбирается автоматически.");
            if (ImGui.Checkbox("Авто-Commence с проверкой YesAlready", ref cfg.AutoCommence)) Save();
            if (ImGui.Checkbox("Выбрать босса и включить автоатаку", ref cfg.AutoPull)) Save();
            if ((cfg.AutoNeed || cfg.OtherLoot != Choice.None) && roll == null) ImGui.TextWrapped("Автоброски недоступны. Распределите добычу вручную.");
            ImGui.Separator();
            if (!Running && player.IsLoaded && (checkedItem != trial.Item || checkedPlayer != player.ContentId || Now >= nextOwnership))
            {
                nextOwnership = Now + 1000;
                checkedItem = trial.Item;
                checkedPlayer = player.ContentId;
                SyncSelf(refresh: true);
            }
            var roster = Running ? team : Members();
            ImGui.TextUnformatted($"Получили   {roster.Count(m => Owners.Contains(m.Id))} / {roster.Length}     •     Побед   {runs}");
            foreach (var m in roster)
            {
                bool has = Owners.Contains(m.Id);
                if (ImGui.Checkbox($"{m.Name}  [{m.World}]##{m.Id}", ref has))
                {
                    if (has) Owners.Add(m.Id); else Owners.Remove(m.Id);
                    Save();
                }
            }
            ImGui.Separator();
            if (Running)
            {
                if (ImGui.Button("Остановить", new Vector2(160, 32))) Stop("Остановлено. Текущая очередь не отменена.");
                if (phase == Phase.Paused)
                {
                    ImGui.SameLine();
                    if (ImGui.Button("Продолжить", new Vector2(160, 32))) Resume();
                }
                if (phase == Phase.Fighting && Bound) DrawControls();
                if (phase == Phase.Fighting) ImGui.TextUnformatted(module ? "BMR • модуль активен" : "BMR • нет активного модуля");
                if (phase == Phase.Looting && ImGui.Button("Сундуки проверены, лут разобран")) manualClear = true;
            }
            else if (Bound)
            {
                ImGui.BeginDisabled(actual == null);
                if (ImGui.Button("Включить", new Vector2(160, 32))) Start(true);
                ImGui.EndDisabled();
                ImGui.SameLine();
                ImGui.TextUnformatted(actual == null ? "Duty не поддерживается или загружается" : "Только текущий Duty");
                DrawControls();
            }
            else if (AtCommence())
            {
                if (ImGui.Button("Включить", new Vector2(160, 32))) Start(invite: true);
                ImGui.SameLine();
                ImGui.TextUnformatted("Commence • только текущий заход");
            }
            else if (ImGui.Button("Запустить", new Vector2(160, 32))) Start();
            ImGui.TextWrapped(status);
            ImGui.Separator();
            if (Running && currentOnly) ImGui.TextWrapped("После выхода плагин остановится без повторной регистрации.");
            else ImGui.TextWrapped("Ручной выход не останавливает фарм. Для остановки используйте /mountloop stop. После паузы — /mountloop resume.");
        }
        finally { ImGui.End(); }
    }
    long nextControls;
    bool? rotationOn, movementOn;

    void DrawControls()
    {
        if (Now >= nextControls)
        {
            nextControls = Now + 350;
            try { rotationOn = Loaded("RotationSolver") ? Active() : null; }
            catch { rotationOn = null; }
            try { movementOn = Loaded("BossModReborn") ? movementStarted && CanMove() : null; }
            catch { movementOn = null; }
        }

        var size = new Vector2((ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) / 2, 32);
        ImGui.BeginDisabled(!rotationOn.HasValue);
        var toggleRsr = ImGui.Button((rotationOn switch
        {
            true => "Отключить RSR",
            false => "Включить RSR Auto",
            null => "RSR недоступен"
        }) + "###rsr", size);
        ImGui.EndDisabled();
        ImGui.SameLine();
        ImGui.BeginDisabled(!movementOn.HasValue);
        var toggleBmr = ImGui.Button((movementOn switch
        {
            true => "Отключить движение BMR",
            false => "Включить движение BMR",
            null => "Движение BMR недоступно"
        }) + "###movement", size);
        ImGui.EndDisabled();
        if (!toggleRsr && !toggleBmr) return;
        nextControls = 0;
        try
        {
            if (toggleRsr)
            {
                var wasOn = Active();
                Rotation(wasOn ? 0 : 1);
                if (Running)
                {
                    cycle.AutoRotation = !wasOn;
                    rotationAttempts = 0;
                    checkCombat = Now + 4000;
                }
            }
            if (toggleBmr)
            {
                var enable = movementOn == false;
                SetMovement(enable);
                if (Running) cycle.AutoMovement = enable;
            }
        }
        catch (Exception ex) { status = "Не удалось переключить режим. " + ex.Message; }
    }
}
