namespace MountLoop;

internal record Member(ulong Id, string Name, uint World);
internal record Trial(uint Duty, uint Item, uint Mount, string Name, string Reward);

internal static class Progress
{
    internal static bool CanNeed(uint target, uint item, bool enabled, bool owned,
        bool needAllowed, bool unrolled, bool sent, bool hasSpace) =>
        enabled && target != 0 && item == target && !owned && needAllowed && unrolled && !sent && hasSpace;

    internal static readonly (uint Duty, uint Item)[] Catalog = [
        (63,7844),(64,7846),(65,7845),(73,7847),(78,8212),(80,9354),
        (87,14086),(89,14085),(91,14087),(135,14088),(170,15432),(184,16562),(224,17007),
        (244,20550),(264,20549),(278,21047),(291,21903),(475,22600),(538,23020),(597,23984),(638,24623),
        (658,26778),(667,26783),(693,28121),(718,30105),(739,30863),(763,32843),(782,33685),
        (791,36001),(803,36000),(846,36912),(871,38464),(924,39492),(950,40391),(965,41493)
    ];

    internal static HashSet<ulong> OwnersFor(Dictionary<uint, HashSet<ulong>> saved, Trial selected) =>
        saved.TryGetValue(selected.Item, out var owners) ? owners : saved[selected.Item] = [];

    internal static bool SyncOwner(HashSet<ulong> owners, ulong self, bool hasMount, bool refresh) =>
        self != 0 && (hasMount ? owners.Add(self) : refresh && owners.Remove(self));

    internal static bool Complete(Member[] party, HashSet<ulong> owners) =>
        party.Length > 0 && party.All(m => m.Id != 0 && owners.Contains(m.Id));

    internal static Member? Winner(Member[] party, string name, uint world)
    {
        var hits = party.Where(m => m.Name == name && (world == 0 || world == m.World)).ToArray();
        return hits.Length == 1 ? hits[0] : null;
    }

    internal static bool Same(Member[] expected, Member[] current) =>
        expected.Length == current.Length && expected.Select(m => m.Id).ToHashSet().SetEquals(current.Select(m => m.Id));
}
