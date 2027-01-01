using Ams.League.Domain;

namespace Ams.League.Tests;

public class NameMatchingTests
{
    [Theory]
    [InlineData("Ana", "García López", "Ana García López")]
    [InlineData("ana", "garcia lopez", "Ána GARCÍA López")]
    [InlineData("Ana", "García López", "Ana García")] // the WCA name has one surname
    [InlineData("Ana", "García", "Ana García López")]
    [InlineData("José Luis", "Pérez de la Fuente", "José Luis Pérez Fuente")]
    [InlineData("Wei", "Zhang", "Wei Zhang (张伟)")]
    [InlineData("María-José", "Ruiz", "María José Ruiz")]
    public void Same_person_names_match(string first, string last, string wca) =>
        Assert.True(NameMatching.Matches(first, last, wca));

    [Theory]
    [InlineData("Ana", "García López", "Ana Martínez López")]
    [InlineData("Ana", "García", "Luis García")]
    [InlineData("Ana", "García López", "García Ana")] // the shorter name must start with the same first name
    [InlineData("Ana", "", "Ana García")] // one word is never enough
    [InlineData("", "", "Ana García")]
    [InlineData("Ana", "García", "")]
    public void Different_names_do_not_match(string first, string last, string wca) =>
        Assert.False(NameMatching.Matches(first, last, wca));

    [Fact]
    public void Words_drop_accents_particles_punctuation_and_brackets() =>
        Assert.Equal(["jose", "luis", "perez", "fuente"], NameMatching.Words("José-Luis Pérez de la Fuente (JL)"));
}
