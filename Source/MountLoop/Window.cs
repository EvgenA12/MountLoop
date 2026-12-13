using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace MountLoop;

public sealed unsafe partial class Plugin
{
    void Draw()
    {
        if (!open) return;
        ImGui.SetNextWindowSize(new Vector2(540, 460), ImGuiCond.FirstUseEver);
        var shown = ImGui.Begin("MountLoop  /  Extreme", ref open);
        try
        {
            if (!shown) return;
            ImGui.BeginDisabled(Running);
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
            ImGui.TextUnformatted(trial.Reward + "   /   Unrestricted Party");
            if (ImGui.Checkbox("Подходить к сундуку через vnavmesh (лидер)", ref cfg.Walk)) Save();
            ImGui.EndDisabled();
            if (ImGui.Checkbox("Авто-Need только на выбранного маунта", ref cfg.AutoNeed)) Save();
            if (cfg.AutoNeed && roll == null) ImGui.TextWrapped("Авто-Need недоступен в этой версии игры. Нажмите Need вручную.");
            ImGui.Separator();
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
                if (phase == Phase.Fighting) ImGui.TextUnformatted(module ? "BMR • модуль активен" : "BMR • нет активного модуля");
                if (phase == Phase.Looting && ImGui.Button("Сундуки проверены, лут разобран")) manualClear = true;
            }
            else if (ImGui.Button("Запустить", new Vector2(160, 32))) Start();
            ImGui.TextWrapped(status);
            ImGui.Separator();
            ImGui.TextWrapped("До запуска выключите AI и RSR. Остальной лут разберите вручную. Закрытие окна не останавливает фарм.");
        }
        finally { ImGui.End(); }
    }
}
