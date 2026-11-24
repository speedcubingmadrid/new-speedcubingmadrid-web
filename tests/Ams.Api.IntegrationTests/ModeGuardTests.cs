using Ams.Api.Hosting;
using Ams.SharedKernel.Configuration;

namespace Ams.Api.IntegrationTests;

public class ModeGuardTests
{
    [Theory]
    [InlineData(AppMode.Staging, "sk_test_abc")]
    [InlineData(AppMode.Staging, "rk_test_abc")]
    [InlineData(AppMode.Production, "sk_live_abc")]
    [InlineData(AppMode.Staging, null)]
    [InlineData(AppMode.Production, "")]
    public void Matching_or_missing_keys_are_accepted(AppMode mode, string? key) => ModeGuard.Verify(mode, key);

    [Theory]
    [InlineData(AppMode.Staging, "sk_live_abc")]
    [InlineData(AppMode.Production, "sk_test_abc")]
    [InlineData(AppMode.Staging, "rk_live_abc")]
    public void Mismatching_keys_abort_startup(AppMode mode, string key) =>
        Assert.Throws<InvalidOperationException>(() => ModeGuard.Verify(mode, key));

    [Fact]
    public void Any_mismatching_key_in_the_list_aborts()
    {
        Assert.Throws<InvalidOperationException>(() => ModeGuard.Verify(AppMode.Staging, "sk_test_ok", "pk_live_bad"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Missing_key_ring_path_aborts_outside_development(string? keysPath) =>
        Assert.Throws<InvalidOperationException>(() => ModeGuard.VerifyDataProtection(isDevelopment: false, keysPath));

    [Fact]
    public void Key_ring_path_is_optional_in_development_and_accepted_when_set()
    {
        ModeGuard.VerifyDataProtection(isDevelopment: true, null);
        ModeGuard.VerifyDataProtection(isDevelopment: false, "/keys");
    }
}
