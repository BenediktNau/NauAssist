using System.Net;
using System.Text;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Ganss.Xss;

namespace NauAssist.Backend.Features.Mail.Client;

/// <summary>
/// Bereinigt Mail-HTML. Die Anzeige läuft zusätzlich in einem iframe ohne Skripte und unter der CSP
/// der App; externe Bilder werden erst nach einem Klick (über <c>/api/mail/image</c>) geladen, damit
/// Absender das Öffnen nicht unbemerkt verfolgen können.
/// </summary>
public static class MailHtml
{
    /// <summary>Attribut, in dem die Adresse eines noch nicht geladenen externen Bildes steht.</summary>
    public const string BlockedImageAttribute = "data-nau-src";

    public static string Sanitize(string html, IReadOnlyDictionary<string, string> inlineImages)
    {
        var sanitizer = Create();
        sanitizer.AllowedTags.Add("style");
        sanitizer.AllowedAttributes.Add("class");
        sanitizer.AllowedAttributes.Add("id");
        sanitizer.AllowedSchemes.Add("cid");
        sanitizer.AllowedSchemes.Add("data");
        sanitizer.PostProcessNode += (_, e) =>
        {
            if (e.Node is not IElement el) return;
            if (el.LocalName == "img") RewriteImage(el, inlineImages);
            else if (el.LocalName == "a")
            {
                // data:-Links könnten eigene Seiten vortäuschen.
                if (!IsLink(el.GetAttribute("href"))) el.RemoveAttribute("href");
                el.SetAttribute("target", "_blank");
                el.SetAttribute("rel", "noopener noreferrer");
            }
        };
        return sanitizer.Sanitize(html);
    }

    /// <summary>HTML aus dem eigenen Editor vor dem Versand: nur Formatierung, keine Bilder oder Styles.</summary>
    public static string SanitizeOutgoing(string html)
    {
        var sanitizer = Create();
        sanitizer.AllowedTags.Clear();
        foreach (var tag in new[]
                 {
                     "p", "div", "br", "b", "strong", "i", "em", "u", "s", "strike", "a", "ul", "ol", "li",
                     "blockquote", "h1", "h2", "h3", "span", "pre", "code",
                 })
        {
            sanitizer.AllowedTags.Add(tag);
        }
        sanitizer.AllowedAttributes.Clear();
        sanitizer.AllowedAttributes.Add("href");
        sanitizer.KeepChildNodes = true;
        return sanitizer.Sanitize(html);
    }

    /// <summary>Lesbarer Text mit Absätzen und Listenpunkten.</summary>
    public static string ToText(string html)
    {
        var doc = new HtmlParser().ParseDocument(html);
        var sb = new StringBuilder();
        if (doc.Body is not null) Append(doc.Body, sb);

        var lines = sb.ToString().Replace('\u00a0', ' ').Split('\n').Select(l => l.Trim());
        var result = new StringBuilder();
        var blank = 0;
        foreach (var line in lines)
        {
            blank = line.Length == 0 ? blank + 1 : 0;
            if (blank <= 1) result.Append(line).Append('\n');
        }
        return result.ToString().Trim();
    }

    public static string FromText(string text) =>
        string.Concat(text.Replace("\r\n", "\n").Split('\n')
            .Select(l => l.Length == 0 ? "<div><br></div>" : $"<div>{WebUtility.HtmlEncode(l)}</div>"));

    private static HtmlSanitizer Create()
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedSchemes.Add("mailto");
        sanitizer.AllowedSchemes.Add("tel");
        foreach (var tag in new[] { "form", "input", "button", "textarea", "select", "option" }) sanitizer.AllowedTags.Remove(tag);
        return sanitizer;
    }

    private static bool IsLink(string? href) =>
        Uri.TryCreate(href, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto" or "tel";

    private static void RewriteImage(IElement img, IReadOnlyDictionary<string, string> inline)
    {
        var src = img.GetAttribute("src") ?? "";
        img.RemoveAttribute("srcset");
        if (src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return;

        img.RemoveAttribute("src");
        if (src.StartsWith("cid:", StringComparison.OrdinalIgnoreCase))
        {
            if (inline.TryGetValue(Uri.UnescapeDataString(src[4..]), out var data)) img.SetAttribute("src", data);
        }
        else if (Uri.TryCreate(src, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            img.SetAttribute(BlockedImageAttribute, src);
        }
    }

    private static void Append(INode node, StringBuilder sb)
    {
        foreach (var child in node.ChildNodes)
        {
            if (child is IText t)
            {
                sb.Append(System.Text.RegularExpressions.Regex.Replace(t.Data, "[ \t\r\n]+", " "));
                continue;
            }
            if (child is not IElement el || el.LocalName is "style" or "script" or "head" or "title") continue;
            if (el.LocalName == "br") { sb.Append('\n'); continue; }

            var block = el.LocalName is "p" or "div" or "tr" or "li" or "ul" or "ol" or "table" or "blockquote"
                or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "section" or "article" or "pre" or "hr";
            if (block && sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
            if (el.LocalName == "li") sb.Append("- ");
            Append(el, sb);
            if (el.LocalName == "td") sb.Append(' ');
            if (block && sb.Length > 0 && sb[^1] != '\n') sb.Append('\n');
            if (el.LocalName == "p") sb.Append('\n');
        }
    }
}
