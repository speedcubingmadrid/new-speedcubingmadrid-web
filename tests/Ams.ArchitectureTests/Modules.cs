using System.Reflection;
using Ams.Audit;
using Ams.Competitions;
using Ams.Content;
using Ams.Identity;
using Ams.Membership;
using Ams.Messaging;

namespace Ams.ArchitectureTests;

internal static class Modules
{
    public static readonly string[] Names = ["Identity", "Membership", "Content", "Messaging", "Competitions", "Audit"];

    public static readonly Dictionary<string, Assembly> Assemblies = new()
    {
        ["Identity"] = typeof(IdentityModule).Assembly,
        ["Membership"] = typeof(MembershipModule).Assembly,
        ["Content"] = typeof(ContentModule).Assembly,
        ["Messaging"] = typeof(MessagingModule).Assembly,
        ["Competitions"] = typeof(CompetitionsModule).Assembly,
        ["Audit"] = typeof(AuditModule).Assembly,
    };

    public static TheoryData<string> Theory()
    {
        var data = new TheoryData<string>();
        foreach (var name in Names)
        {
            data.Add(name);
        }

        return data;
    }
}
