using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace HeyueGal.Toolbox.Services;

/// <summary>
/// 严格白名单 HTML 清洗：远程 Wiki 内容在注入 WebView 页面前必须经过此清洗。
/// 只保留展示所需的标签、属性、CSS 声明与 URL 协议；脚本、事件属性、危险标签及其内容一律移除。
/// 清洗失败时返回空字符串（绝不透传原始内容）。
/// </summary>
public static class HtmlSanitizer
{
    private static readonly HashSet<string> AllowedTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "section", "div", "p", "span", "br", "hr", "h1", "h2", "h3", "h4", "h5", "h6",
        "b", "strong", "i", "em", "u", "s", "strike", "del", "ins", "sub", "sup", "small", "mark",
        "ul", "ol", "li", "blockquote", "code", "pre",
        "a", "img", "figure", "figcaption",
        "table", "thead", "tbody", "tfoot", "tr", "td", "th"
    };

    private static readonly HashSet<string> VoidTags = new(StringComparer.OrdinalIgnoreCase) { "br", "hr", "img", "wbr", "col" };

    // 整段丢弃（含内容）的标签；其中不含正文展示所需元素
    private static readonly string[] DropContentTags =
    {
        "script", "style", "iframe", "frame", "frameset", "object", "embed", "applet", "noscript",
        "template", "svg", "math", "form", "textarea", "select", "option", "button", "title", "head",
        "link", "meta", "base", "audio", "video", "source", "track", "canvas", "dialog"
    };

    private static readonly HashSet<string> GlobalAttrs = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "style", "title", "dir", "lang"
    };

    private static readonly Dictionary<string, HashSet<string>> TagAttrs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a"] = new(StringComparer.OrdinalIgnoreCase) { "href" },
        ["img"] = new(StringComparer.OrdinalIgnoreCase) { "src", "alt", "width", "height" },
        ["td"] = new(StringComparer.OrdinalIgnoreCase) { "colspan", "rowspan", "width", "height", "align" },
        ["th"] = new(StringComparer.OrdinalIgnoreCase) { "colspan", "rowspan", "width", "height", "align", "scope" },
        ["table"] = new(StringComparer.OrdinalIgnoreCase) { "width", "border", "cellpadding", "cellspacing" },
        ["ol"] = new(StringComparer.OrdinalIgnoreCase) { "start" },
        ["li"] = new(StringComparer.OrdinalIgnoreCase) { "value" }
    };

    private static readonly HashSet<string> AllowedCssProps = new(StringComparer.OrdinalIgnoreCase)
    {
        "font-size", "font-weight", "font-style", "font-family", "color", "background-color", "background",
        "text-align", "text-decoration", "text-indent", "line-height", "letter-spacing", "white-space",
        "width", "height", "max-width", "max-height", "min-width", "min-height",
        "margin", "margin-top", "margin-right", "margin-bottom", "margin-left",
        "padding", "padding-top", "padding-right", "padding-bottom", "padding-left",
        "border", "border-top", "border-right", "border-bottom", "border-left",
        "border-color", "border-width", "border-style", "border-radius", "border-collapse",
        "vertical-align", "word-break", "overflow-wrap", "word-wrap", "opacity", "list-style-type"
    };

    private static readonly Regex TagToken = new(@"<(/?)([a-zA-Z][a-zA-Z0-9]*)((?:""[^""]*""|'[^']*'|[^>])*)>", RegexOptions.Compiled);
    private static readonly Regex AttrToken = new(@"([a-zA-Z_:][-a-zA-Z0-9_:.]*)(?:\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+)))?", RegexOptions.Compiled);
    private static readonly Regex CssDecl = new(@"[^;]+", RegexOptions.Compiled);
    private static readonly Regex BadCssValue = new(@"url\s*\(|expression\s*\(|javascript|@import|behavior|-moz-binding|\\|/\*", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CssValueChars = new(@"^[A-Za-z0-9#%.,()\-\s'""+!/]+$", RegexOptions.Compiled);
    private static readonly Regex UrlSpace = new(@"[\s\x00-\x1F]+", RegexOptions.Compiled);
    private static readonly Regex IdPattern = new(@"^[A-Za-z0-9_\-\.]{1,80}$", RegexOptions.Compiled);
    private static readonly Regex NumericAttr = new(@"^[0-9]{1,4}%?$", RegexOptions.Compiled);
    private static readonly Regex SafeToken = new(@"^[A-Za-z\-]{1,20}$", RegexOptions.Compiled);
    private static readonly Regex AlignValue = new(@"^(left|right|center|justify|top|middle|bottom|baseline|row|col|rowgroup|colgroup)$", RegexOptions.Compiled);
    private static readonly Regex DirValue = new(@"^(ltr|rtl|auto)$", RegexOptions.Compiled);
    private static readonly Regex ControlChars = new(@"[\x00-\x08\x0B\x0C\x0E-\x1F]", RegexOptions.Compiled);

    public static string Sanitize(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        try
        {
            var s = html;
            // 1) 先整段移除危险标签及其内容，循环至稳定（防嵌套/拆分绕过），再清掉残留的开闭标签
            foreach (var tag in DropContentTags)
            {
                var pair = new Regex($@"<\s*{tag}\b[^>]*>[\s\S]*?<\s*/\s*{tag}\s*>", RegexOptions.IgnoreCase);
                for (var i = 0; i < 12; i++)
                {
                    var next = pair.Replace(s, "");
                    if (next == s) break;
                    s = next;
                }
                s = Regex.Replace(s, $@"<\s*/?\s*{tag}\b[^>]*>", "", RegexOptions.IgnoreCase);
            }
            // 2) 注释 / CDATA / 声明 / 处理指令
            s = Regex.Replace(s, @"<!--[\s\S]*?-->", "");
            s = Regex.Replace(s, @"<!\[CDATA\[[\s\S]*?\]\]>", "");
            s = Regex.Replace(s, @"<![^>]*>", "");
            s = Regex.Replace(s, @"<\?[\s\S]*?\?>", "");

            // 3) 逐 token 按白名单重建；文本中的 '<' 统一转义
            var sb = new StringBuilder(s.Length);
            var pos = 0;
            foreach (Match m in TagToken.Matches(s))
            {
                if (m.Index > pos)
                {
                    var text = s.Substring(pos, m.Index - pos);
                    sb.Append(text.Replace("<", "&lt;"));
                }
                pos = m.Index + m.Length;
                var closing = m.Groups[1].Value == "/";
                var tag = m.Groups[2].Value.ToLowerInvariant();
                var attrRaw = m.Groups[3].Value;
                if (!AllowedTags.Contains(tag)) continue; // 未在白名单：去标签保留内容
                if (closing)
                {
                    if (!VoidTags.Contains(tag)) sb.Append("</").Append(tag).Append('>');
                    continue;
                }
                var attrs = BuildAttrs(tag, attrRaw);
                if (tag == "a") attrs += " target=\"_blank\" rel=\"noopener noreferrer\"";
                sb.Append('<').Append(tag).Append(attrs);
                if (VoidTags.Contains(tag)) sb.Append(" />"); else sb.Append('>');
            }
            if (pos < s.Length)
            {
                var tail = s.Substring(pos);
                sb.Append(tail.Replace("<", "&lt;"));
            }
            return sb.ToString();
        }
        catch (Exception ex)
        {
            Logger.Write("html sanitize failed: " + ex.Message);
            return "";
        }
    }

    private static string BuildAttrs(string tag, string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var sb = new StringBuilder();
        foreach (Match m in AttrToken.Matches(raw))
        {
            var name = m.Groups[1].Value.ToLowerInvariant();
            var hasVal = m.Groups[2].Success || m.Groups[3].Success || m.Groups[4].Success;
            var val = m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Success ? m.Groups[3].Value : m.Groups[4].Success ? m.Groups[4].Value : "";
            var okGlobal = GlobalAttrs.Contains(name);
            var okTag = TagAttrs.TryGetValue(tag, out var allowed) && allowed.Contains(name);
            if (!okGlobal && !okTag) continue;
            if (!hasVal) continue;
            var clean = CleanAttr(name, val);
            if (clean == null) continue;
            sb.Append(' ').Append(name).Append("=\"").Append(WebUtility.HtmlEncode(clean)).Append('"');
        }
        return sb.ToString();
    }

    private static string CleanAttr(string name, string val)
    {
        var v = (val ?? "").Trim();
        switch (name)
        {
            case "style": return CleanStyle(v);
            case "id": return IdPattern.IsMatch(v) ? v : null;
            case "href": return CleanUrl(v, true, false);
            case "src": return CleanUrl(v, false, true);
            case "alt":
                var alt = WebUtility.HtmlDecode(v);
                return alt.Length > 300 ? alt.Substring(0, 300) : alt;
            case "title":
                var tt = WebUtility.HtmlDecode(v);
                return tt.Length > 200 ? tt.Substring(0, 200) : tt;
            case "dir": return DirValue.IsMatch(v.ToLowerInvariant()) ? v.ToLowerInvariant() : null;
            case "lang": return SafeToken.IsMatch(v) ? v : null;
            case "width": case "height": case "colspan": case "rowspan": case "border":
            case "cellpadding": case "cellspacing": case "start": case "value":
                return NumericAttr.IsMatch(v) ? v : null;
            case "align": case "scope":
                return AlignValue.IsMatch(v.ToLowerInvariant()) ? v.ToLowerInvariant() : null;
            default:
                return null;
        }
    }

    private static string CleanStyle(string raw)
    {
        var val = WebUtility.HtmlDecode(raw ?? "");
        var parts = new List<string>();
        foreach (Match m in CssDecl.Matches(val))
        {
            var decl = m.Value.Trim();
            var idx = decl.IndexOf(':');
            if (idx <= 0) continue;
            var prop = decl.Substring(0, idx).Trim().ToLowerInvariant();
            var value = decl.Substring(idx + 1).Trim().TrimEnd('!').Trim(); // 忽略 !important
            if (prop.Length == 0 || value.Length == 0 || value.Length > 200) continue;
            if (!AllowedCssProps.Contains(prop)) continue;
            if (BadCssValue.IsMatch(value)) continue;
            if (!CssValueChars.IsMatch(value)) continue;
            parts.Add(prop + ": " + value);
        }
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    private static string CleanUrl(string raw, bool allowMailto, bool allowRelative)
    {
        var v = WebUtility.HtmlDecode(raw ?? "").Trim();
        if (v.Length == 0 || v.Length > 2048) return null;
        if (ControlChars.IsMatch(v)) return null;
        var compact = UrlSpace.Replace(v, "").ToLowerInvariant();
        if (compact.StartsWith("http://") || compact.StartsWith("https://")) return v;
        if (allowMailto && compact.StartsWith("mailto:")) return v;
        if (allowRelative && !compact.StartsWith("//") && compact.IndexOf(':') < 0) return v;
        return null;
    }
}
