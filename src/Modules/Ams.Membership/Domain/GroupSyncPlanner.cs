namespace Ams.Membership.Domain;

/// <summary>What one sync run does to the members' Google Group. All addresses lower case.</summary>
/// <param name="Add">Wanted and not in the group: add, then mark as managed.</param>
/// <param name="Adopt">Wanted and already in the group but not marked: mark as managed (removed when the membership ends).</param>
/// <param name="Remove">Managed, in the group and no longer wanted: remove, then forget.</param>
/// <param name="Forget">Managed but neither in the group (taken out by hand) nor wanted: forget.</param>
/// <param name="RemovalsHeld">True when <paramref name="Remove"/> was emptied by the safety limit.</param>
internal sealed record GroupSyncPlan(
    IReadOnlyList<string> Add,
    IReadOnlyList<string> Adopt,
    IReadOnlyList<string> Remove,
    IReadOnlyList<string> Forget,
    bool RemovalsHeld);

/// <summary>
/// Reconciliation of the members' Google Group (phase 1). Only addresses the web manages are removed, so whatever the board
/// adds by hand (and is not a member's address) stays. A run that would remove more than <see cref="MaxRemovalShare"/> of the
/// managed addresses (and more than <see cref="RemovalFloor"/>) holds every removal: that looks like a bug or an empty read,
/// not like real cancellations, and the board is told through the run log.
/// </summary>
internal static class GroupSyncPlanner
{
    public const double MaxRemovalShare = 0.5;
    public const int RemovalFloor = 10;

    public static GroupSyncPlan Plan(IEnumerable<string> wanted, IEnumerable<string> inGroup, IEnumerable<string> managed)
    {
        var want = Set(wanted);
        var current = Set(inGroup);
        var ours = Set(managed);

        var add = want.Where(a => !current.Contains(a)).Order(StringComparer.Ordinal).ToList();
        var adopt = want.Where(a => current.Contains(a) && !ours.Contains(a)).Order(StringComparer.Ordinal).ToList();
        var remove = ours.Where(a => current.Contains(a) && !want.Contains(a)).Order(StringComparer.Ordinal).ToList();
        var forget = ours.Where(a => !current.Contains(a) && !want.Contains(a)).Order(StringComparer.Ordinal).ToList();

        var held = remove.Count > RemovalFloor && remove.Count > ours.Count * MaxRemovalShare;
        return new GroupSyncPlan(add, adopt, held ? [] : remove, forget, held);
    }

    private static HashSet<string> Set(IEnumerable<string> addresses) =>
        [.. addresses.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim().ToLowerInvariant())];
}
