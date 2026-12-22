using System.Globalization;
using System.Net;
using System.Text;

namespace DoorsHandler.Core.Export;

/// <summary>
/// Writes exported modules as one self-contained HTML report: a contents list, then each module as
/// a document (headings and text indented by level) with its attributes and figures. It runs no
/// scripts and loads nothing from the internet; figures are linked from the figures folder.
/// </summary>
public static class ModuleHtmlExporter
{
    private const string Style = """
        :root{color-scheme:light dark;--bg:#fff;--fg:#1d2330;--muted:#5d6675;--line:#d9dde3;--head:#eef2f7;--accent:#2f5d8c}
        @media (prefers-color-scheme:dark){:root{--bg:#1e1f22;--fg:#e6e7ea;--muted:#a0a6b0;--line:#3f4248;--head:#2b2d31;--accent:#6fa8e8}}
        body{font:14px/1.45 "Segoe UI",system-ui,sans-serif;background:var(--bg);color:var(--fg);margin:24px;max-width:1400px}
        h1{font-size:22px;margin:0 0 4px}h2{font-size:18px;margin:32px 0 4px;color:var(--accent)}
        .meta,.path{color:var(--muted);margin:0 0 12px}a{color:var(--accent)}
        .error{color:#c0392b}
        table{border-collapse:collapse;width:100%;margin-top:8px}
        th,td{border:1px solid var(--line);padding:6px 8px;text-align:left;vertical-align:top}
        th{background:var(--head);position:sticky;top:0}
        td.id{white-space:nowrap;color:var(--muted)}
        .heading{font-weight:600}.text{white-space:pre-wrap}
        .attrs{color:var(--muted);font-size:12px;margin-top:4px}
        .attrs b{font-weight:600}
        .links{font-size:12px;margin-top:4px;padding-left:0;list-style:none}
        .links li{color:var(--muted)}.links .dir{color:var(--accent);font-weight:600}
        img{max-width:420px;max-height:320px;display:block;margin-top:6px;border:1px solid var(--line)}
        @media print{th{position:static}h2{break-before:page}img{max-width:100%}}
        """;

    public static string ToHtml(IReadOnlyList<ModuleExportResult> results, DoorsSessionInfo? session, DateTimeOffset exportedAt)
    {
        var html = new StringBuilder();
        html.Append("<!doctype html>\n<html lang=\"en\"><head><meta charset=\"utf-8\">")
            .Append("<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; style-src 'unsafe-inline'; img-src 'self' file: data:\">")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
            .Append("<title>").Append(Encode(Title(results))).Append("</title><style>").Append(Style).Append("</style></head><body>\n");

        html.Append("<h1>").Append(Encode(Title(results))).Append("</h1><p class=\"meta\">Exported ")
            .Append(Encode(exportedAt.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture)));
        if (session is not null)
        {
            html.Append(" by ").Append(Encode(session.UserName)).Append(" from database ").Append(Encode(session.DatabaseName))
                .Append(" (DOORS ").Append(Encode(session.Version)).Append(')');
        }

        html.Append("</p>\n");

        if (results.Count > 1)
        {
            html.Append("<nav><ul>");
            for (var i = 0; i < results.Count; i++)
            {
                var r = results[i];
                html.Append("<li><a href=\"#m").Append(i + 1).Append("\">").Append(Encode(r.Module.FullName)).Append("</a>");
                html.Append(r.Succeeded ? $" ({r.Content!.Objects.Count:N0} objects)" : " — <span class=\"error\">not exported</span>");
                html.Append("</li>");
            }

            html.Append("</ul></nav>\n");
        }

        for (var i = 0; i < results.Count; i++)
        {
            AppendModule(html, results[i], i + 1);
        }

        html.Append("</body></html>\n");
        return html.ToString();
    }

    private static string Title(IReadOnlyList<ModuleExportResult> results) =>
        results.Count == 1 ? results[0].Module.Name : $"DOORS modules ({results.Count})";

    private static void AppendModule(StringBuilder html, ModuleExportResult result, int number)
    {
        html.Append("<section id=\"m").Append(number).Append("\"><h2>").Append(Encode(result.Module.Name)).Append("</h2>")
            .Append("<p class=\"path\">").Append(Encode(result.Module.FullName));
        if (result.Content is { Description.Length: > 0 } described)
        {
            html.Append(" — ").Append(Encode(described.Description));
        }

        html.Append("</p>\n");
        if (!result.Succeeded)
        {
            html.Append("<p class=\"error\">This module could not be exported: ").Append(Encode(result.Error?.Message ?? "unknown error"))
                .Append("</p></section>\n");
            return;
        }

        var content = result.Content!;
        var figures = result.Figures.ToLookup(f => f.AbsoluteNumber);
        var links = (result.Links ?? []).ToLookup(l => l.AbsoluteNumber);
        var attributes = content.AttributeDefinitions.Select(a => a.Name).ToList();
        html.Append("<table><thead><tr><th>ID</th><th>Heading / text</th></tr></thead><tbody>\n");
        foreach (var o in content.Objects)
        {
            var indent = Math.Max(0, o.Level - 1) * 20;
            html.Append("<tr><td class=\"id\">").Append(Encode(o.Identifier.Length > 0 ? o.Identifier : o.AbsoluteNumber.ToString(CultureInfo.InvariantCulture)))
                .Append("</td><td style=\"padding-left:").Append(indent + 8).Append("px\">");
            if (o.Heading.Length > 0) html.Append("<div class=\"heading\">").Append(Encode(o.Heading)).Append("</div>");
            if (o.Text.Length > 0) html.Append("<div class=\"text\">").Append(Encode(o.Text)).Append("</div>");

            var values = attributes
                .Select(a => (Name: a, Value: o.Attributes.TryGetValue(a, out var v) ? v : string.Empty))
                .Where(a => a.Value.Length > 0)
                .ToList();
            if (values.Count > 0)
            {
                html.Append("<div class=\"attrs\">");
                html.AppendJoin(" · ", values.Select(a => $"<b>{Encode(a.Name)}:</b> {Encode(a.Value)}"));
                html.Append("</div>");
            }

            if (links.Contains(o.AbsoluteNumber))
            {
                html.Append("<ul class=\"links\">");
                foreach (var link in links[o.AbsoluteNumber])
                {
                    var outgoing = link.Direction == DoorsLinkDirection.Outgoing;
                    html.Append("<li><span class=\"dir\">").Append(outgoing ? "→" : "←").Append("</span> ");
                    if (link.LinkModule.Length > 0)
                    {
                        html.Append(Encode(link.LinkModule[(link.LinkModule.LastIndexOf('/') + 1)..])).Append(": ");
                    }

                    html.Append(Encode(link.OtherText)).Append(" <span title=\"").Append(Encode(link.OtherModule)).Append("\">(")
                        .Append(Encode(link.OtherModule[(link.OtherModule.LastIndexOf('/') + 1)..])).Append(")</span></li>");
                }

                html.Append("</ul>");
            }

            foreach (var figure in figures[o.AbsoluteNumber])
            {
                var src = Encode(EscapePath(figure.Path));
                html.Append("<a href=\"").Append(src).Append("\"><img src=\"").Append(src).Append("\" alt=\"Figure ")
                    .Append(figure.Index).Append(" of object ").Append(o.AbsoluteNumber).Append("\"></a>");
            }

            html.Append("</td></tr>\n");
        }

        html.Append("</tbody></table></section>\n");
    }

    /// <summary>Encodes each segment of a relative path for use in a URL (spaces, #, %, ...).</summary>
    private static string EscapePath(string relativePath) =>
        string.Join('/', relativePath.Split('/').Select(Uri.EscapeDataString));

    private static string Encode(string value) => WebUtility.HtmlEncode(value);
}
