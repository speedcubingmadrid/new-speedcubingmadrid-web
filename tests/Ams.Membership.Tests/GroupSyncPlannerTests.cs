using Ams.Identity.Contracts;
using Ams.Membership.Domain;

namespace Ams.Membership.Tests;

public class GroupSyncPlannerTests
{
    [Fact]
    public void Adds_the_missing_removes_only_managed_addresses_and_adopts_members_already_there()
    {
        var plan = GroupSyncPlanner.Plan(
            wanted: ["ana@x.es", "Luis@X.es", "eva@x.es"],
            inGroup: ["luis@x.es", "junta@x.es", "old@x.es"],
            managed: ["old@x.es", "gone@x.es"]);

        Assert.Equal(["ana@x.es", "eva@x.es"], plan.Add);
        Assert.Equal(["luis@x.es"], plan.Adopt);
        Assert.Equal(["old@x.es"], plan.Remove); // junta@ was added by hand: never removed
        Assert.Equal(["gone@x.es"], plan.Forget); // taken out by hand and no longer wanted
        Assert.False(plan.RemovalsHeld);
    }

    [Fact]
    public void A_managed_address_taken_out_by_hand_comes_back_while_it_is_wanted()
    {
        var plan = GroupSyncPlanner.Plan(["ana@x.es"], [], ["ana@x.es"]);

        Assert.Equal(["ana@x.es"], plan.Add);
        Assert.Empty(plan.Forget);
    }

    [Fact]
    public void Too_many_removals_at_once_are_held()
    {
        var managed = Enumerable.Range(0, 30).Select(i => $"m{i}@x.es").ToList();

        var plan = GroupSyncPlanner.Plan([], managed, managed);

        Assert.True(plan.RemovalsHeld);
        Assert.Empty(plan.Remove);

        var few = GroupSyncPlanner.Plan(managed.Skip(5), managed, managed);
        Assert.False(few.RemovalsHeld);
        Assert.Equal(5, few.Remove.Count);
    }

    [Fact]
    public void Addresses_follow_the_recipient_rule_without_duplicates()
    {
        var info = new AccountMailInfo("Lucía", " lucia@x.es ", HasOwnAccess: true, EmailConfirmed: true, GuardianEmails: ["Padre@x.es", "madre@x.es"]);

        Assert.Equal(["lucia@x.es"], NotificationRecipientsRule.Addresses(NotificationRecipients.Member, info, "padre@x.es"));
        Assert.Equal(["Padre@x.es", "madre@x.es"], NotificationRecipientsRule.Addresses(NotificationRecipients.Guardian, info, "padre@x.es"));
        Assert.Equal(
            ["Padre@x.es", "madre@x.es", "tia@x.es", "lucia@x.es"],
            NotificationRecipientsRule.Addresses(NotificationRecipients.Guardian | NotificationRecipients.Member, info, "tia@x.es"));
    }
}
