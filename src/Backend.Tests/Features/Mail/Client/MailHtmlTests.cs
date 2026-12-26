using AwesomeAssertions;
using NauAssist.Backend.Features.Mail.Client;

namespace NauAssist.Backend.Tests.Features.Mail.Client;

public sealed class MailHtmlTests
{
    private static readonly Dictionary<string, string> None = [];

    [Fact]
    public void Sanitize_RemovesActiveContent()
    {
        var html = MailHtml.Sanitize(
            """<p onclick="x()">Hallo</p><script>alert(1)</script><iframe src="https://x"></iframe><form action="https://x"><input></form><a href="javascript:alert(1)">a</a><a href="data:text/html,x">b</a>""",
            None);

        html.Should().Contain("Hallo");
        html.Should().NotContainAny("script", "onclick", "iframe", "<form", "<input", "data:text");
    }

    [Fact]
    public void Sanitize_BlocksRemoteImages_ButKeepsInlineOnes()
    {
        var html = MailHtml.Sanitize(
            """<img src="https://tracker.example/p.gif?id=1"><img src="cid:logo@x"><img src="cid:fehlt">""",
            new Dictionary<string, string> { ["logo@x"] = "data:image/png;base64,AAAA" });

        html.Should().NotContain(" src=\"https://");
        html.Should().Contain("data-nau-src=\"https://tracker.example/p.gif?id=1\"");
        html.Should().Contain("src=\"data:image/png;base64,AAAA\"");
        html.Should().NotContain("cid:");
    }

    [Fact]
    public void Links_OpenOutsideTheApp()
    {
        MailHtml.Sanitize("""<a href="https://example.org">x</a>""", None)
            .Should().Contain("target=\"_blank\"").And.Contain("noopener");
    }

    [Fact]
    public void Outgoing_KeepsFormattingOnly()
    {
        var html = MailHtml.SanitizeOutgoing("""<div style="color:red"><b>Fett</b> <img src=x onerror=alert(1)><font>Text</font></div><ul><li>eins</li></ul>""");
        html.Should().Be("<div><b>Fett</b> Text</div><ul><li>eins</li></ul>");
    }

    [Fact]
    public void ToText_KeepsParagraphsAndLists()
    {
        MailHtml.ToText("<div>Hallo Anna,</div><div><br></div><div>zwei Punkte:</div><ul><li>eins</li><li>zwei</li></ul><p>Gruß</p>")
            .Should().Be("Hallo Anna,\n\nzwei Punkte:\n- eins\n- zwei\nGruß");
    }

    [Theory]
    [InlineData("a@b.de", true)]
    [InlineData("Anna <a@b.de>, c@d.de; e@f.de", true)]
    [InlineData("", true)]
    [InlineData("anna", false)]
    [InlineData("a@b.de, quatsch", false)]
    public void AddressLists(string input, bool ok) => MailComposer.TryParseList(input, out _).Should().Be(ok);
}
