using AwesomeAssertions;
using NauAssist.Backend.Features.Mail.Client;

namespace NauAssist.Backend.Tests.Features.Mail;

public sealed class PlusAddressTests
{
    [Theory]
    [InlineData("Rechnungen", "Anna <mail+rechnungen@example.org>", "mail+rechnungen@example.org")]
    [InlineData("P&c", "\"P&C\" <mail+p&c@example.org>, x@example.net", "mail+p&c@example.org")]
    [InlineData("Lego", "from a.example.net by mx.example.org for <mail+lego@example.org>; Mon, 28 Dec 2026", "mail+lego@example.org")]
    [InlineData("Rechnungen", "mail@example.org", null)]
    [InlineData("Rechnungen", "mail+rechnungen-alt@example.org", null)]
    [InlineData("Rechnungen", "mail+alt.rechnungen@example.org", null)]
    [InlineData("Re.", "mail+rex@example.org", null)]
    public void Find_MatchesTagWithFolderName(string folder, string header, string? expected) =>
        PlusAddress.Find(folder, ["ohne Adresse", header]).Should().Be(expected);
}
