using AwesomeAssertions;
using NauAssist.Backend.Features.Mail.Client;

namespace NauAssist.Backend.Tests.Features.Mail;

public class MailAddressBookTests
{
    [Theory]
    [InlineData("Luise Bauer", "Luise Bauer", "lb@x.de", 3)]
    [InlineData("luise bauer", "Bauer, Luise", "lb@x.de", 3)]
    [InlineData("Luise Bauer", "", "luise.bauer@x.de", 3)]
    [InlineData("Luise Bauer", "", "luisebauer@x.de", 1)]
    [InlineData("Jörg Müller", "", "joerg.mueller@x.de", 3)]
    [InlineData("Joerg Mueller", "Jörg Müller", "jm@x.de", 3)]
    [InlineData("Anna", "Annalena Weber", "aw@x.de", 2)]
    [InlineData("Hausverwaltung", "Info", "info@hausverwaltung-nord.de", 1)]
    [InlineData("Frau Bauer", "Luise Bauer", "lb@x.de", 3)]
    [InlineData("Luise Bauer", "Tom Bauer", "tom@x.de", 0)]
    [InlineData("Anna", "Johanna Weber", "johanna@x.de", 0)]
    public void Score_MatchesNames(string query, string name, string address, int expected) =>
        MailAddressBook.Score(MailAddressBook.Tokens(query), name, address).Should().Be(expected);

    [Fact]
    public void Spellings_CoverUmlauts()
    {
        MailAddressBook.Spellings("Mueller").Should().BeEquivalentTo("mueller", "müller");
        MailAddressBook.Spellings("Müller").Should().BeEquivalentTo("müller", "mueller");
        MailAddressBook.Spellings("Bauer").Should().Equal("bauer");
    }

    [Theory]
    [InlineData("Schreibe eine Mail an Luise Bauer, dass ich komme", "Luise Bauer")]
    [InlineData("schreib an Frau Dr. Bauer wegen Freitag", "Bauer")]
    [InlineData("E-Mail an luise@x.de: bin krank", "luise@x.de")]
    [InlineData("Schreibe, dass ich an Weihnachten komme", null)]
    [InlineData("Kürze den Text deutlich.", null)]
    public void NamedRecipient_ReadsInstruction(string instruction, string? expected) =>
        MailAiWriter.NamedRecipient(instruction).Should().Be(expected);
}
