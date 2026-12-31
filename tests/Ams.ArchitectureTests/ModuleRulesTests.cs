using Ams.SharedKernel.Results;
using NetArchTest.Rules;

namespace Ams.ArchitectureTests;

/// <summary>Enforces the module rules of <c>initial-docs/dev-guide/01-conventions.md</c> (D-004).</summary>
public class ModuleRulesTests
{
    public static TheoryData<string> ModuleNames => Modules.Theory();

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Only_contracts_and_the_module_class_are_public(string module)
    {
        var assembly = Modules.Assemblies[module];
        var root = $"Ams.{module}";

        var result = Types.InAssembly(assembly)
            .That().DoNotResideInNamespaceStartingWith($"{root}.Contracts")
            .And().DoNotHaveName($"{module}Module")
            // EF-generated migration classes are public by default and carry no behaviour.
            .And().DoNotResideInNamespace($"{root}.Infrastructure.Migrations")
            .ShouldNot().BePublic()
            .GetResult();

        Assert.True(result.IsSuccessful, "Public types outside Contracts: " + string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Module_exposes_registration_methods_and_an_api_contract(string module)
    {
        var assembly = Modules.Assemblies[module];

        var moduleType = assembly.GetType($"Ams.{module}.{module}Module");
        Assert.NotNull(moduleType);
        Assert.True(moduleType.IsPublic && moduleType.IsAbstract && moduleType.IsSealed, "Module class must be public static.");
        Assert.NotNull(moduleType.GetMethod($"Add{module}Module"));
        Assert.NotNull(moduleType.GetMethod($"Map{module}Endpoints"));

        var api = assembly.GetType($"Ams.{module}.Contracts.I{module}Api");
        Assert.NotNull(api);
        Assert.True(api.IsPublic && api.IsInterface);
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Module_only_uses_other_modules_through_their_contracts(string module)
    {
        var forbidden = Modules.Names
            .Where(other => other != module)
            .SelectMany(other => new[]
            {
                $"Ams.{other}.Domain",
                $"Ams.{other}.Application",
                $"Ams.{other}.Infrastructure",
                $"Ams.{other}.Endpoints",
                $"Ams.{other}.{other}Module",
            })
            .Append("Ams.Api")
            .ToArray();

        var result = Types.InAssembly(Modules.Assemblies[module]).Should().NotHaveDependencyOnAny(forbidden).GetResult();

        Assert.True(result.IsSuccessful, "Forbidden dependencies in: " + string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Domain_does_not_depend_on_ef_or_aspnet(string module)
    {
        var assembly = Modules.Assemblies[module];

        var result = Types.InAssembly(assembly)
            .That().ResideInNamespaceStartingWith($"Ams.{module}.Domain")
            .ShouldNot().HaveDependencyOnAny("Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "Npgsql", "Hangfire")
            .GetResult();

        Assert.True(result.IsSuccessful, "Domain types with infrastructure dependencies: " + string.Join(", ", result.FailingTypeNames ?? []));
    }

    [Fact]
    public void SharedKernel_depends_on_no_project_of_the_solution()
    {
        var assembly = typeof(Result).Assembly;

        var referenced = assembly.GetReferencedAssemblies()
            .Select(a => a.Name!)
            .Where(n => n.StartsWith("Ams.", StringComparison.Ordinal))
            .ToArray();
        Assert.Empty(referenced);

        var result = Types.InAssembly(assembly)
            .Should().NotHaveDependencyOnAny(
                "Ams.Api", "Ams.Identity", "Ams.Membership", "Ams.Content", "Ams.Messaging",
                "Ams.Competitions", "Ams.Audit", "Ams.League", "Ams.Wca", "Ams.Stripe", "Ams.Google", "Ams.Pdf")
            .GetResult();
        Assert.True(result.IsSuccessful);
    }
}
