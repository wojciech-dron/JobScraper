using System.Text.RegularExpressions;

namespace JobScraper.Web.Features.CustomScrapers.Logic.Validation;

public static class DomSnapshotSanitizer
{
    public const int MaxLength = 24_000;

    public static string Sanitize(string snapshot)
    {
        var bounded = snapshot[..Math.Min(snapshot.Length, MaxLength)];
        foreach (var pattern in new[]
        {
            @"[\w.+-]+@[\w.-]+\.[a-zA-Z]{2,}",
            @"(?i)(?:bearer\s+|(?:api[_-]?key|token|secret|password|authorization)\s*[:=]\s*)[^\s<>""']+",
            @"[a-zA-Z0-9_+/=-]{32,}",
        })
            bounded = Regex.Replace(bounded, pattern, "[REDACTED]", RegexOptions.None, TimeSpan.FromSeconds(1));
        return bounded[..Math.Min(bounded.Length, MaxLength)];
    }

    internal const string CaptureScript = """
        () => {
            const excluded = new Set(['SCRIPT','STYLE','NOSCRIPT','FORM','INPUT','TEXTAREA','SELECT','OPTION',
                'META','LINK','IFRAME','OBJECT','EMBED','SVG','TEMPLATE']);
            let budget = 24000, nodes = 0;
            const escape = value => value.replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
            const take = value => { const text = value.slice(0, Math.max(0, budget)); budget -= text.length; return text; };
            const visit = node => {
                if (budget <= 0 || ++nodes > 2000) return '';
                if (node.nodeType === 3) return take(escape((node.textContent || '').slice(0, 256)));
                if (node.nodeType !== 1 || excluded.has(node.tagName) || node.hidden ||
                    node.hasAttribute('contenteditable') || node.getAttribute('aria-hidden') === 'true' ||
                    /secret|token|password|credential|api.?key/i.test(node.id + ' ' + node.className)) return '';
                let result = take('<' + node.tagName.toLowerCase());
                for (const name of ['id','class','role','aria-label']) {
                    const value = node.getAttribute(name);
                    if (value) result += take(' ' + name + '="' + escape(value.slice(0, 120)) + '"');
                }
                if (node.tagName === 'A') {
                    try {
                        const url = new URL(node.getAttribute('href'), location.href);
                        if (/^https?:$/.test(url.protocol)) result += take(' href="' + escape((url.origin + url.pathname).slice(0, 256)) + '"');
                    } catch {}
                }
                result += take('>');
                for (const child of node.childNodes) {
                    if (budget <= 0 || nodes > 2000) break;
                    result += visit(child);
                }
                return result + take('</' + node.tagName.toLowerCase() + '>');
            };
            return visit(document.body || document.documentElement);
        }
        """;
}