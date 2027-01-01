using Ams.League.Domain;
using NetArchTest.Rules;

namespace Ams.League.Tests;

/// <summary>The league engine is pure (01-conventions rule 5): no DB, HTTP, files, clock or randomness.</summary>
public class EnginePurityTests
{
    [Fact]
    public void Domain_uses_no_io_clock_or_randomness()
    {
        var result = Types.InAssembly(typeof(SorAms).Assembly)
            .That().ResideInNamespaceStartingWith("Ams.League.Domain")
            .ShouldNot().HaveDependencyOnAny(
                "Microsoft.EntityFrameworkCore",
                "Microsoft.AspNetCore",
                "Microsoft.Extensions",
                "Npgsql",
                "Hangfire",
                "System.Net",
                "System.IO",
                "System.Random",
                "System.TimeProvider",
                "System.Threading.Tasks",
                "Ams.SharedKernel")
            .GetResult();

        Assert.True(result.IsSuccessful, "Impure engine types: " + string.Join(", ", result.FailingTypeNames ?? []));
    }
}
