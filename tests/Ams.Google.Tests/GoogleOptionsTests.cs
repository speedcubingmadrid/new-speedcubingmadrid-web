using Ams.SharedKernel.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ams.Google.Tests;

public class GoogleOptionsTests
{
    [Fact]
    public void The_members_group_follows_the_server_mode()
    {
        var options = new GoogleOptions();

        Assert.Equal("notificaciones-socios@speedcubingmadrid.org", options.MembersGroupFor(AppMode.Production));
        Assert.Equal("socios-dev@speedcubingmadrid.org", options.MembersGroupFor(AppMode.Staging));
    }

    [Fact]
    public void The_staging_group_cannot_be_the_production_group()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Google:MembersGroupStaging"] = "Notificaciones-Socios@speedcubingmadrid.org",
        }).Build();
        using var provider = new ServiceCollection().AddLogging().AddGoogleIntegration(configuration).BuildServiceProvider();

        Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<GoogleOptions>>().Value);
    }
}
