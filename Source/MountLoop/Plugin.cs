using Dalamud.Configuration;
using Dalamud.Game.Chat;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Command;
using Dalamud.Game.DutyState;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using QueueState = FFXIVClientStructs.FFXIV.Client.Enums.ContentsFinderQueueState;
using Inventory = FFXIVClientStructs.FFXIV.Client.Game.InventoryManager;

namespace MountLoop;

[Serializable]
public sealed class Settings : IPluginConfiguration
{
    public int Version { get; set; } = 1;
    public uint Duty = 63;
    public Dictionary<uint, HashSet<ulong>> Owners = new();
    public bool Walk;
    public bool AutoNeed = true;
}

public sealed unsafe partial class Plugin : IDalamudPlugin
{
    const string Command = "/mountloop";
    readonly IDalamudPluginInterface pi;
    readonly ICommandManager commands;
    readonly IFramework frame;
    readonly IPartyList party;
    readonly IPlayerState player;
    readonly IDutyState duty;
    readonly ICondition condition;
    readonly IChatGui chat;
    readonly IGameGui gui;
    readonly IObjectTable objects;
    readonly IPluginLog log;
    readonly Settings cfg;
    readonly List<Trial> trials = [];
    Trial trial;
    Member[] team = [];
    string status = "Выберите бой и отметьте тех, у кого уже есть маунт.";
    bool open, leader, combat, moving, sawLoot, manualClear, module, uncertain;
    int runs;
    string? priorPreset;
    bool priorDisabled, changedFinder, priorUnsynced, priorSync, dropSeen, awarded;
    long next, since, nextInteract, emptySince, checkCombat;
    static long Now => Environment.TickCount64;
    enum Phase { Idle, Waiting, Submitted, Accepted, Fighting, Looting, Leaving }
    Phase phase;
    bool Running => phase != Phase.Idle;
    HashSet<ulong> Owners => cfg.Owners.TryGetValue(trial.Item, out var ids) ? ids : cfg.Owners[trial.Item] = [];

    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IFramework frame,
        IPartyList party, IPlayerState player, IDutyState duty, ICondition condition, IChatGui chat,
        IGameGui gui, IObjectTable objects, IDataManager data, IPluginLog log, ISigScanner scanner)
    {
        this.pi = pi; this.commands = commands; this.frame = frame; this.party = party; this.player = player;
        this.duty = duty; this.condition = condition; this.chat = chat; this.gui = gui; this.objects = objects; this.log = log;
        cfg = pi.GetPluginConfig() as Settings ?? new();
        if (scanner.TryScanText(NeedSignature, out var address))
            roll = (delegate* unmanaged<Loot*, RollResult, uint, void>)address;
        else log.Warning("Auto-Need unavailable. Roll manually.");
        var duties = data.GetExcelSheet<ContentFinderCondition>();
        var items = data.GetExcelSheet<Item>();
        foreach (var (id, item) in Progress.Catalog)
        {
            var row = duties.GetRow(id);
            var reward = items.GetRow(item);
            var action = reward.ItemAction.Value;
            if (row.AllowUndersized && row.ContentType.RowId == 4 && action.Action.RowId == 1322)
                trials.Add(new(id, item, action.Data[0], row.Name.ExtractText(), reward.Name.ExtractText()));
        }
        trial = trials.Find(t => t.Duty == cfg.Duty) ?? trials.First();
        commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = "Окно фарма Extreme. /mountloop stop — остановить." });
        pi.UiBuilder.Draw += Draw;
        pi.UiBuilder.OpenMainUi += Show;
        pi.UiBuilder.OpenConfigUi += Show;
        frame.Update += Update;
        duty.DutyCompleted += Cleared;
        chat.LogMessage += OnLog; chat.ChatMessage += OnChat;
    }

    void Show() => open = true;
    void OnCommand(string _, string args)
    {
        if (args.Trim().Equals("stop", StringComparison.OrdinalIgnoreCase)) Stop("Остановлено.");
        else open = !open;
    }
    void Save() => pi.SavePluginConfig(cfg);
    Member[] Members()
    {
        if (!player.IsLoaded || player.ContentId == 0) return [];
        if (party.Length == 0) return [new(player.ContentId, player.CharacterName, player.HomeWorld.RowId)];
        return party.Select(m => new Member(m.ContentId, m.Name.TextValue, m.World.RowId)).ToArray();
    }
    bool IsLeader() => party.Length == 0 || party[(int)party.PartyLeaderIndex]?.ContentId == player.ContentId;
    bool HaveItem() => player.IsLoaded && (PlayerState.Instance()->IsMountUnlocked(trial.Mount)
        || Inventory.Instance()->GetInventoryItemCount(trial.Item) > 0);
    void SyncSelf()
    {
        if (HaveItem() && Owners.Add(player.ContentId)) Save();
    }
    bool Loaded(string name) => pi.InstalledPlugins.Any(p => p.InternalName == name && p.IsLoaded);
    bool Module() => pi.GetIpcSubscriber<bool>("BossMod.HasActiveModule").InvokeFunc();
    bool Active() => pi.GetIpcSubscriber<bool>("RotationSolverReborn.AutorotationActive").InvokeFunc();
    void Rotation(int mode) => pi.GetIpcSubscriber<int, object>("RotationSolverReborn.ChangeOperatingMode").InvokeAction(mode);

    void Engage()
    {
        module = Module();
        priorPreset = pi.GetIpcSubscriber<string>("BossMod.Presets.GetActive").InvokeFunc();
        priorDisabled = pi.GetIpcSubscriber<bool>("BossMod.Presets.GetForceDisabled").InvokeFunc();
        combat = true;
        if (!commands.ProcessCommand("/bmrai on")) throw new InvalidOperationException("Нет команды /bmrai.");
        if (!Active()) Rotation(1);
        checkCombat = Now + 4000;
    }
    void Safe(System.Action action)
    {
        try { action(); } catch (Exception e) { log.Error(e, "MountLoop cleanup"); status = "Проверьте отключение AI и RSR вручную."; }
    }
    void Disengage()
    {
        if (!combat) return;
        combat = false;
        Safe(() => Rotation(0));
        Safe(() => commands.ProcessCommand("/bmrai off"));
        if (priorDisabled) Safe(() => pi.GetIpcSubscriber<bool>("BossMod.Presets.SetForceDisabled").InvokeFunc());
        else if (!string.IsNullOrEmpty(priorPreset))
            Safe(() => pi.GetIpcSubscriber<string, bool>("BossMod.Presets.SetActive").InvokeFunc(priorPreset));
    }
    void RestoreFinder()
    {
        if (!changedFinder) return;
        changedFinder = false;
        var finder = ContentsFinder.Instance();
        if (finder != null && finder->IsUnrestrictedParty && !finder->IsLevelSync)
        {
            finder->IsUnrestrictedParty = priorUnsynced;
            finder->IsLevelSync = priorSync;
        }
    }
    void HaltWalk()
    {
        if (!moving) return;
        moving = false;
        Safe(() => pi.GetIpcSubscriber<object>("vnavmesh.Path.Stop").InvokeAction());
    }
    void Set(Phase value, string text)
    {
        phase = value; since = Now; status = text;
    }
    void Stop(string reason)
    {
        Set(Phase.Idle, reason);
        Disengage(); HaltWalk(); RestoreFinder();
        chat.Print("[MountLoop] " + status);
    }
    void Start()
    {
        if (Running) return;
        try
        {
            team = Members();
            if (team.Length == 0 || party.IsAlliance || team.Any(m => m.Id == 0) ||
                team.Select(m => m.Id).Distinct().Count() != team.Length || !team.Any(m => m.Id == player.ContentId))
            { status = "Дождитесь загрузки обычной группы."; return; }
            if (Bound || condition[ConditionFlag.InDutyQueue] || ContentsFinder.Instance()->QueueInfo.QueueState != QueueState.None)
            { status = "Начните вне задания и очереди."; return; }
            if (!Loaded("BossModReborn") || !Loaded("RotationSolver") || Loaded("BossMod"))
            { status = "Нужны BossModReborn и RotationSolver. Отключите обычный BossMod."; return; }
            SyncSelf();
            if (Progress.Complete(team, Owners)) { status = "Маунт уже есть у всех."; return; }
            module = Module();
            if (Active()) { status = "Перед стартом выключите RSR. Плагин включит Auto в бою."; return; }
            leader = IsLeader(); runs = 0; uncertain = false;
            Wait();
        }
        catch (Exception ex) { Fail(ex); }
    }
    void Wait() => Set(Phase.Waiting, leader ? "Подготовка к регистрации…" : "Ожидаю приглашения лидера…");
    bool Bound => condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] || condition[ConditionFlag.BoundByDuty95];
    void Fail(Exception ex)
    {
        log.Error(ex, "MountLoop");
        Stop("Ошибка. Проверьте /xllog и доступность IPC. " + ex.Message);
    }
    public void Dispose()
    {
        frame.Update -= Update;
        duty.DutyCompleted -= Cleared;
        chat.LogMessage -= OnLog; chat.ChatMessage -= OnChat;
        pi.UiBuilder.Draw -= Draw;
        pi.UiBuilder.OpenMainUi -= Show;
        pi.UiBuilder.OpenConfigUi -= Show;
        commands.RemoveHandler(Command);
        Disengage(); HaltWalk(); RestoreFinder();
    }
}



