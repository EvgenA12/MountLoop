using System.Text.Json;

namespace MountLoop;

public enum Choice { None, Need, Pass, Greed }
internal enum CommenceOwner { Local, YesAlready, Unknown }
internal readonly record struct LootKey(uint Chest, uint Index, uint Item);

internal sealed class Cycle
{
    readonly Dictionary<LootKey, (long At, Choice Choice)> sentRolls = new();
    internal int RollCount { get; private set; }

    internal bool ClaimRoll(LootKey key, Choice choice, long now, bool passOnly, out bool expired)
    {
        expired = false;
        if (choice == Choice.None) return false;
        if (sentRolls.TryGetValue(key, out var last))
        {
            expired = now - last.At > 5000;
            if (!expired || !passOnly || choice != Choice.Pass || last.Choice == Choice.Pass) return false;
        }
        sentRolls[key] = (now, choice);
        RollCount++;
        return true;
    }
    internal readonly Dictionary<uint, (long At, int Attempts)> Interactions = new();
    internal readonly HashSet<uint> Opened = new();
    internal uint? ConfirmedDuty;
    internal Trial? ResolveTrial(List<Trial> catalog, Trial current, bool leader, uint id)
    {
        if (leader || ConfirmedDuty.HasValue || Commenced)
            return current.Duty == id ? current : null;
        return catalog.Find(t => t.Duty == id);
    }

    internal bool AutoMovement = true, AutoRotation = true;
    internal bool Pulled, Commenced;
    internal bool Targeted { get; set; }
    internal bool InBattle { get; set; }

    internal static bool StableExit(bool bound, long now, ref long? firstOutside)
    {
        if (bound) { firstOutside = null; return false; }
        firstOutside ??= now;
        return now - firstOutside >= 2000;
    }
    internal long? EmptyFrom;
    internal CommenceOwner Owner;
    internal long? ReadySince;
    internal long? InvalidSince;
    long? queueStarted;

    internal bool QueueTimedOut(long now, bool inQueue)
    {
        if (!inQueue) { queueStarted = null; return false; }
        queueStarted ??= now;
        return now - queueStarted >= 180000;
    }
    internal bool HasInvite => ReadySince.HasValue || Commenced || InvalidSince.HasValue;

    internal void ResetInvite(bool keepDuty)
    {
        if (!keepDuty) ConfirmedDuty = null;
        Commenced = false;
        Owner = CommenceOwner.Local;
        ReadySince = InvalidSince = queueStarted = null;
    }

    internal bool StableMismatch(long now, bool invalid)
    {
        if (!invalid) { InvalidSince = null; return false; }
        InvalidSince ??= now;
        return now - InvalidSince >= 5000;
    }

    internal static Choice Decide(uint target, uint item, bool owned, bool autoMount, Choice other,
        bool allowsNeed, bool allowsPass, bool unrolled, bool sent, bool space,
        bool allowsGreed = false, bool isMount = false)
    {
        if (!unrolled || sent || item is 0 or uint.MaxValue || target == 0) return Choice.None;
        if (item == target || isMount)
        {
            if (!autoMount) return Choice.None;
            if (owned) return allowsPass ? Choice.Pass : Choice.None;
            return item == target && allowsNeed && space ? Choice.Need : Choice.None;
        }
        // For non-mounts, owned means a unique item already in inventory.
        if (owned) return allowsPass && other != Choice.None ? Choice.Pass : Choice.None;
        if (allowsPass && (other == Choice.Pass ||
            (other is Choice.Need or Choice.Greed && !allowsNeed && !allowsGreed)))
            return Choice.Pass;
        if (!space) return Choice.None;
        if (other == Choice.Need && allowsNeed) return Choice.Need;
        return (other is Choice.Need or Choice.Greed) && allowsGreed ? Choice.Greed : Choice.None;
    }

    internal static bool Distributed(bool awarded, float time) => awarded && time <= 0;

    internal bool CanExit(long now, bool pending, bool evidence, bool unopened, bool present, bool othersLeft)
    {
        if (pending || !evidence || unopened) { EmptyFrom = null; return false; }
        EmptyFrom ??= now;
        return now - EmptyFrom >= 1500 && (!present || othersLeft);
    }

    internal bool ClaimCommence(long now, bool ready)
    {
        ReadySince ??= now;
        if (!ready || Commenced || Owner != CommenceOwner.Local || now - ReadySince < 1200) return false;
        return Commenced = true;
    }

    internal static CommenceOwner ReadSettings(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        if (root.TryGetProperty("Enabled", out var enabled) && !enabled.GetBoolean()) return CommenceOwner.Local;
        if (!root.TryGetProperty("ContentsFinderConfirmEnabled", out var enabledConfirm)) return CommenceOwner.Unknown;
        return enabledConfirm.GetBoolean() ? CommenceOwner.YesAlready : CommenceOwner.Local;
    }

    internal bool ClaimPull(bool inCombat, bool autoAttacking, bool targetReady)
    {
        if (inCombat || autoAttacking) Pulled = true;
        if (Pulled || !targetReady) return false;
        return Pulled = true;
    }
}
