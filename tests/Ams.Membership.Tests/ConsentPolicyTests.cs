using System.Globalization;
using Ams.Identity.Contracts;
using Ams.Membership.Application;
using Ams.Membership.Domain;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Membership.Tests;

public class ConsentPolicyTests
{
    private static FakeTimeProvider At(string utc)
    {
        var clock = new FakeTimeProvider();
        clock.SetUtcNow(DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture));
        return clock;
    }

    private static AccountAge Age(string birth, string nowUtc = "2026-11-19T12:00:00Z") =>
        AgeRules.Describe(DateOnly.Parse(birth, CultureInfo.InvariantCulture), At(nowUtc));

    // ---- age bands at the 13/14/17/18 boundaries (today = 2026-11-19, Madrid) ---------------------------------------

    [Theory]
    [InlineData("2013-11-20", 12, true, true)]  // turns 13 tomorrow
    [InlineData("2013-11-19", 13, true, true)]  // 13th birthday today
    [InlineData("2012-11-20", 13, true, true)]  // turns 14 tomorrow: still under 14
    [InlineData("2012-11-19", 14, true, false)] // 14th birthday today: consents are their own
    [InlineData("2009-11-20", 16, true, false)]
    [InlineData("2009-11-19", 17, true, false)] // 17th birthday today
    [InlineData("2008-11-20", 17, true, false)] // turns 18 tomorrow: still a minor
    [InlineData("2008-11-19", 18, false, false)] // 18th birthday today: adult
    public void Age_bands(string birth, int age, bool minor, bool under14)
    {
        var result = Age(birth);
        Assert.Equal(age, result.Age);
        Assert.Equal(minor, result.IsMinor);
        Assert.Equal(under14, result.IsUnder14);
    }

    [Fact]
    public void Age_uses_the_Madrid_calendar_date()
    {
        // 23:30 UTC on 18 Nov is already 19 Nov in Madrid (UTC+1): the 14th birthday has arrived.
        Assert.False(Age("2012-11-19", "2026-11-18T23:30:00Z").IsUnder14);
        Assert.True(Age("2012-11-19", "2026-11-18T12:00:00Z").IsUnder14);
    }

    [Fact]
    public void Leap_day_birthday_turns_18_on_1_March_in_a_non_leap_year()
    {
        Assert.True(Age("2008-02-29", "2026-02-28T12:00:00Z").IsMinor);
        Assert.False(Age("2008-02-29", "2026-03-01T12:00:00Z").IsMinor);
    }

    // ---- who gives the consent ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("2013-11-19", true)]
    [InlineData("2012-11-20", true)]
    [InlineData("2012-11-19", false)]
    [InlineData("2009-11-19", false)]
    [InlineData("2008-11-19", false)]
    public void Consent_is_given_by_a_guardian_only_under_14(string birth, bool guardian) =>
        Assert.Equal(guardian, ConsentPolicy.ConsentGivenByGuardian(Age(birth)));

    [Theory]
    [InlineData("2013-11-19", true)]
    [InlineData("2012-11-19", true)]
    [InlineData("2008-11-20", true)]
    [InlineData("2008-11-19", false)]
    public void Guardian_data_is_required_below_18(string birth, bool required) =>
        Assert.Equal(required, ConsentPolicy.GuardianDataRequired(Age(birth)));

    [Fact]
    public void Consents_need_a_birth_date()
    {
        Assert.Equal(("birthDate", "birth_date_required"), ConsentPolicy.CannotAnswer(null, hasGuardianData: true));
    }

    [Fact]
    public void Under_14_cannot_answer_without_guardian_data_but_14_to_17_and_adults_can()
    {
        Assert.Equal(("guardian", "guardian_data_required"), ConsentPolicy.CannotAnswer(Age("2013-11-19"), hasGuardianData: false));
        Assert.Null(ConsentPolicy.CannotAnswer(Age("2013-11-19"), hasGuardianData: true));
        Assert.Null(ConsentPolicy.CannotAnswer(Age("2012-11-19"), hasGuardianData: false));
        Assert.Null(ConsentPolicy.CannotAnswer(Age("2008-11-19"), hasGuardianData: false));
    }

    // ---- keep|delete decision at 18 ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("2008-11-20", true, false, false)] // 17: nothing to decide yet
    [InlineData("2008-11-19", true, false, true)]  // 18 with data: decide
    [InlineData("2008-11-19", true, true, false)]  // 18 and kept
    [InlineData("2008-11-19", false, false, false)] // 18 and no data
    public void Guardian_decision_is_pending_from_18_while_data_remains(string birth, bool hasData, bool kept, bool pending) =>
        Assert.Equal(pending, ConsentPolicy.GuardianDecisionPending(Age(birth), hasData, kept));

    // ---- profile completeness ----------------------------------------------------------------------------------------

    [Fact]
    public void Profile_is_complete_with_birth_date_nif_for_adults_guardian_for_minors_and_data_processing()
    {
        var adult = Age("2000-01-01");
        var minor = Age("2012-11-19");
        Assert.False(ConsentPolicy.ProfileComplete(null, false, true, true));
        Assert.False(ConsentPolicy.ProfileComplete(adult, false, false, true));
        Assert.False(ConsentPolicy.ProfileComplete(adult, false, true, false));
        Assert.True(ConsentPolicy.ProfileComplete(adult, false, true, true));
        Assert.False(ConsentPolicy.ProfileComplete(minor, false, true, false));
        Assert.False(ConsentPolicy.ProfileComplete(minor, true, false, false));
        Assert.True(ConsentPolicy.ProfileComplete(minor, true, true, false));
    }

    [Fact]
    public void Nif_is_required_from_18_only()
    {
        Assert.True(ConsentPolicy.NifRequired(Age("2000-01-01")));
        Assert.False(ConsentPolicy.NifRequired(Age("2012-11-19")));
    }
}

public class ConsentTextsTests
{
    [Fact]
    public void Every_type_has_a_current_draft_text_in_Spanish()
    {
        foreach (var type in ConsentTypes.All)
        {
            var text = ConsentTexts.Current(type);
            Assert.StartsWith("> **BORRADOR", text, StringComparison.Ordinal);
            Assert.Contains("U-11", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Only_data_processing_is_required_and_the_types_match_the_spec()
    {
        Assert.Equal(["data_processing", "telegram", "photos", "publish_data", "newsletter"], ConsentTypes.All);
        Assert.Equal(["data_processing"], ConsentTypes.All.Where(ConsentTypes.IsRequired));
        Assert.True(ConsentTypes.IsKnown("photos"));
        Assert.False(ConsentTypes.IsKnown("Photos"));
        Assert.False(ConsentTypes.IsKnown(null));
    }

    [Fact]
    public void An_unknown_text_version_is_an_error() =>
        Assert.Throws<InvalidOperationException>(() => ConsentTexts.Get("photos", "v99"));
}
