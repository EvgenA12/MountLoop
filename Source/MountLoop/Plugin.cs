using Dalamud.Game.Addon.Lifecycle;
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
    public Choice? OtherLoot;
    // Read the old switches when upgrading an existing profile.
    public bool AutoGreed;
    public bool AutoPass = true;
    public bool AutoPull = true;
    public bool AutoCommence = true;
}

public sealed unsafe partial class Plugin : IDalamudPlugin
{
    const string Command = "/mountloop";
    readonly IDalamudPluginInterface pi;
    readonly ICommandManager commands;
    readonly IFramework frame;
    readonly IDataManager gameData;
    bool checkingRotation, movementStarted;
    readonly IPartyList party;
    readonly IPlayerState player;
    readonly IDutyState duty;
    readonly ICondition condition;
    readonly IChatGui chat;
    readonly IGameGui gui;
    readonly IObjectTable objects;
    readonly IPluginLog log;
    readonly ITargetManager targets;
    readonly IAddonLifecycle lifecycle;
    readonly IClientState client;
    Cycle cycle = new();
    long? blockedSince, departedSince, mismatchedSince;
    int queueFailures, rotationAttempts;
    ulong self;
    uint trialTerritory;
    readonly Dictionary<uint, uint> territories = new();
    bool victory;
    Phase beforePause;
    readonly Settings cfg;
    readonly List<Trial> trials = [];
    Trial trial;
    Member[] team = [];
    string status = "Свой маунт проверяется автоматически. Отметьте остальных владельцев.";
    bool open, leader, combat, moving, sawLoot, manualClear, module, uncertain;
    int runs;
    string? priorPreset;
    bool priorDisabled, changedFinder, priorUnsynced, priorSync, dropSeen, awarded;
    long next, since, nextInteract, checkCombat;
    static long Now => Environment.TickCount64;
    enum Phase { Idle, Waiting, Submitted, Accepted, Fighting, Looting, Leaving, Paused }
    Phase phase;
    bool Running => phase != Phase.Idle;
    HashSet<ulong> Owners => Progress.OwnersFor(cfg.Owners, trial);

    public Plugin(IDalamudPluginInterface pi, ICommandManager commands, IFramework frame,
        IPartyList party, IPlayerState player, IDutyState duty, ICondition condition, IChatGui chat,
        IGameGui gui, IObjectTable objects, IDataManager data, IPluginLog log, ISigScanner scanner, ITargetManager targets, IAddonLifecycle lifecycle, IClientState client)
    {
        gameData = data;
        this.targets = targets; this.lifecycle = lifecycle; this.client = client;
        this.pi = pi; this.commands = commands; this.frame = frame; this.party = party; this.player = player;
        this.duty = duty; this.condition = condition; this.chat = chat; this.gui = gui; this.objects = objects; this.log = log;
        cfg = pi.GetPluginConfig() as Settings ?? new();
        cfg.OtherLoot ??= cfg.AutoGreed ? Choice.Greed : cfg.AutoPass ? Choice.Pass : Choice.None;
        if (scanner.TryScanText(NeedSignature, out var address))
            roll = (delegate* unmanaged<Loot*, RollResult, uint, void>)address;
        else log.Warning("Auto-Need unavailable. Roll manually.");
        var duties = data.GetExcelSheet<ContentFinderCondition>();
        var items = data.GetExcelSheet<Item>();
        foreach (var (id, item) in Progress.Catalog)
        {
            var row = duties.GetRow(id);
            territories[id] = row.TerritoryType.RowId;
            var reward = items.GetRow(item);
            var action = reward.ItemAction.Value;
            if (row.AllowUndersized && row.ContentType.RowId == 4 && action.Action.RowId == 1322)
                trials.Add(new(id, item, action.Data[0], row.Name.ExtractText(), reward.Name.ExtractText()));
        }
        trial = trials.Find(t => t.Duty == cfg.Duty) ?? trials.First();
        commands.AddHandler(Command, new CommandInfo(OnCommand) { HelpMessage = "Фарм Extreme. /mountloop stop — остановить, /mountloop resume — продолжить." });
        pi.UiBuilder.Draw += Draw;
        pi.UiBuilder.OpenMainUi += Show;
        pi.UiBuilder.OpenConfigUi += Show;
        lifecycle.RegisterListener(AddonEvent.PreSetup, "ContentsFinderConfirm", BeforeConfirm);
        duty.DutyRecommenced += RestartFight;
        frame.Update += Update;
        duty.DutyCompleted += Cleared;
        chat.LogMessage += OnLog; chat.ChatMessage += OnChat;
    }

    void Show() => open = true;
    void OnCommand(string _, string args)
    {
        if (args.Trim().Equals("stop", StringComparison.OrdinalIgnoreCase)) Stop("Остановлено.");
        else if (args.Trim().Equals("resume", StringComparison.OrdinalIgnoreCase)) Resume();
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
    void SyncSelf(bool refresh = false)
    {
        if (!player.IsLoaded || player.ContentId == 0 || PlayerState.Instance() == null || Inventory.Instance() == null) return;
        if (Progress.SyncOwner(Owners, player.ContentId, HaveItem(), refresh)) Save();
    }
    bool Loaded(string name) => pi.InstalledPlugins.Any(p => p.InternalName == name && p.IsLoaded);
    bool Module() => pi.GetIpcSubscriber<bool>("BossMod.HasActiveModule").InvokeFunc();
    bool Active() => pi.GetIpcSubscriber<bool>("RotationSolverReborn.AutorotationActive").InvokeFunc();
    void Rotation(int mode) => pi.GetIpcSubscriber<int, object>("RotationSolverReborn.ChangeOperatingMode").InvokeAction(mode);

    bool? previousMovement;
    bool MovementAllowed()
    {
        var values = pi.GetIpcSubscriber<List<string>, bool, List<string>>("BossMod.Configuration")
            .InvokeFunc(["AIConfig", "ForbidMovement"], false);
        if (values.Count == 1 && bool.TryParse(values[0], out var forbidden)) return !forbidden;
        throw new InvalidOperationException("BMR не вернул состояние движения.");
    }

    void AllowMovement(bool allow)
    {
        pi.GetIpcSubscriber<List<string>, bool, List<string>>("BossMod.Configuration")
            .InvokeFunc(["AIConfig", "ForbidMovement", (!allow).ToString()], false);
        if (MovementAllowed() != allow) throw new InvalidOperationException("BMR не изменил режим движения.");
    }

    void RestoreMovement()
    {
        if (previousMovement is not bool allowed) return;
        AllowMovement(allowed);
        previousMovement = null;
    }

    bool CanMove()
    {
        try { return MovementAllowed(); }
        catch (Exception ex)
        {
            log.Debug(ex, "BMR movement setting unavailable, using /bmrai");
            return true;
        }
    }

    void SetMovement(bool enabled)
    {
        if (enabled)
        {
            if (!CanMove())
            {
                previousMovement ??= false;
                AllowMovement(true);
            }
            if (!commands.ProcessCommand("/bmrai on")) throw new InvalidOperationException("Нет команды /bmrai.");
            movementStarted = true;
        }
        else
        {
            if (!commands.ProcessCommand("/bmrai off")) throw new InvalidOperationException("Нет команды /bmrai.");
            movementStarted = false;
            RestoreMovement();
        }
        nextControls = 0;
    }

    void Engage()
    {
        module = Module();
        priorPreset = pi.GetIpcSubscriber<string>("BossMod.Presets.GetActive").InvokeFunc();
        priorDisabled = pi.GetIpcSubscriber<bool>("BossMod.Presets.GetForceDisabled").InvokeFunc();
        combat = true;
        if (cycle.AutoMovement) SetMovement(true);
        rotationAttempts = 0;
        if (cycle.AutoRotation && !Active()) { Rotation(1); rotationAttempts++; }
        checkCombat = Now + 4000;
    }
    void Safe(System.Action action)
    {
        try { action(); } catch (Exception e) { log.Error(e, "MountLoop cleanup"); status = "Проверьте отключение AI и RSR вручную."; }
    }
    void Disengage()
    {
        if (movementStarted) Safe(() => SetMovement(false));
        else Safe(RestoreMovement);
        if (!combat) return;
        combat = false;
        Safe(() => Rotation(0));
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
        if (Running && currentOnly && leader) trial = trials.Find(t => t.Duty == cfg.Duty) ?? trials.First();
        Set(Phase.Idle, reason);
        Disengage(); HaltWalk(); RestoreFinder();
        chat.Print("[MountLoop] " + status);
    }
    bool currentOnly;
    Trial? CurrentTrial() => trials.Find(t => t.Duty == duty.ContentFinderCondition.RowId);
    bool GearRun => cfg.OtherLoot is Choice.Need or Choice.Greed;

    bool AtCommence()
    {
        var finder = ContentsFinder.Instance();
        return finder != null && finder->QueueInfo.QueueState is QueueState.Ready or QueueState.Accepted;
    }

    void Start(bool inside = false, bool invite = false)
    {
        if (Running) return;
        try
        {
            team = Members();
            if (team.Length == 0 || party.IsAlliance || team.Any(m => m.Id == 0) ||
                team.Select(m => m.Id).Distinct().Count() != team.Length || !team.Any(m => m.Id == player.ContentId))
            { status = "Дождитесь загрузки обычной группы."; return; }
            var finder = ContentsFinder.Instance();
            if (inside != Bound || (!inside && finder == null)) { status = "Дождитесь загрузки Duty Finder."; return; }
            if (invite && (!AtCommence() || !ValidInvite(finder)))
            { status = "Нужно действующее приглашение в Unrestricted Party без синхронизации и с обычным лутом."; return; }
            if (!inside && !invite && (condition[ConditionFlag.InDutyQueue] || finder->QueueInfo.QueueState != QueueState.None))
            { status = "Дождитесь приглашения Commence."; return; }
            if (!Loaded("BossModReborn") || !Loaded("RotationSolver") || Loaded("BossMod"))
            { status = "Нужны BossModReborn и RotationSolver. Отключите обычный BossMod."; return; }
            leader = IsLeader();
            if (invite)
            {
                var id = finder->QueueInfo.PoppedQueueEntry.Id;
                var selected = trials.Find(t => t.Duty == id);
                if (selected == null) { status = "Испытание не поддерживается."; return; }
                module = Module();
                FollowTrial(selected, remember: !leader);
                currentOnly = true;
                self = player.ContentId;
                runs = queueFailures = 0;
                checkingRotation = false;
                Wait();
                cycle.ConfirmedDuty = selected.Duty;
                cycle.Owner = ConfirmOwner();
                cycle.ReadySince = Now;
                cycle.Commenced = finder->QueueInfo.QueueState == QueueState.Accepted;
                next = nextInteract = 0;
                Set(cycle.Commenced ? Phase.Accepted : Phase.Submitted, "Включено для текущего приглашения.");
                return;
            }
            if (inside)
            {
                var actual = CurrentTrial();
                if (actual == null) { status = "Текущее испытание не поддерживается или ещё загружается."; return; }
                FollowTrial(actual, remember: !leader);
            }
            else if (leader) SyncSelf(refresh: true);
            if (!inside && !GearRun && leader && Progress.Complete(team, Owners)) { status = "Маунт уже есть у всех."; return; }
            module = Module();
            currentOnly = inside;
            if (inside)
            {
                self = player.ContentId;
                runs = queueFailures = 0;
                checkingRotation = false;
                Wait();
                cycle.ConfirmedDuty = trial.Duty;
                next = nextInteract = 0;
                victory = clearedDuty == trial.Duty || PendingLoot();
                if (victory) Disengage();
                Set(victory ? Phase.Looting : Phase.Fighting, "Включено для текущего Duty.");
                return;
            }
            if (!commands.ProcessCommand("/bmrai off")) { status = "Не удалось отключить AI BMR."; return; }
            movementStarted = false;
            RestoreMovement();
            Rotation(0);
            checkingRotation = true;
            runs = queueFailures = 0; uncertain = victory = false;
            self = player.ContentId;
            Wait();
        }
        catch (Exception ex) { Fail(ex); }
    }
    void Wait()
    {
        cycle = new();
        blockedSince = departedSince = mismatchedSince = null;
        trialTerritory = territories[trial.Duty];
        sawLoot = manualClear = uncertain = dropSeen = awarded = victory = false;
        Set(Phase.Waiting, leader ? "Подготовка к регистрации…" : "Ожидаю приглашения лидера…");
    }
    bool Bound => condition[ConditionFlag.BoundByDuty] || condition[ConditionFlag.BoundByDuty56] || condition[ConditionFlag.BoundByDuty95];
    void Fail(Exception ex)
    {
        log.Error(ex, "MountLoop");
        if (Running) Pause("Ошибка. Проверьте /xllog. " + ex.Message); else status = ex.Message;
    }
    public void Dispose()
    {
        lifecycle.UnregisterListener(AddonEvent.PreSetup, "ContentsFinderConfirm", BeforeConfirm);
        duty.DutyRecommenced -= RestartFight;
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
