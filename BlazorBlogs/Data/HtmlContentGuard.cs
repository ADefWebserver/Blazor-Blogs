using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using BlazorBlogs.Mcp;
using Microsoft.Extensions.Options;

namespace BlazorBlogs.Data;

/// <summary>
/// Finds HTML that a tool may not add. Posts, newsletters and the site header are shown as
/// raw HTML, so a script in them would run in the session of an administrator and could
/// approve requests. Only listed elements and attributes are allowed. What was already in
/// the stored text may stay.
/// </summary>
public sealed class HtmlContentGuard(IOptionsMonitor<McpOptions> options)
{
    private const int MaxDepth = 250;
    private const int MaxDescription = 200;
    private const string PageStart = "<!DOCTYPE html><html><head></head><body>";
    private const string TooDeep = "The elements are nested too deeply.";
    private const string NotClosed = "A tag, a quote or a comment is not closed.";

    // What could close an open tag, quote or comment
    private static readonly string[] Closers = ["", ">", "'>", "\">", "-->"];

    private static readonly HashSet<string> Elements = Set(
        "a abbr address b blockquote br caption cite code dd del details dfn div dl dt em figcaption figure font " +
        "h1 h2 h3 h4 h5 h6 hr i ins kbd li mark ol p pre q s samp small span strike strong sub summary sup time tt u ul var " +
        "article aside col colgroup footer header main nav section table tbody td tfoot th thead tr " +
        "img picture source video audio track iframe");

    private static readonly HashSet<string> CommonAttributes = Set(
        "class id style title lang dir align valign width height role");

    private static readonly Dictionary<string, HashSet<string>> ElementAttributes = CreateElementAttributes();

    private static readonly HashSet<string> AddressAttributes = Set("href src srcset poster cite");
    private static readonly HashSet<string> Schemes = Set("http https mailto tel");
    private static readonly string[] ImageData = ["data:image/png", "data:image/jpeg", "data:image/gif", "data:image/webp"];

    /// <summary>
    /// Describes what the new HTML adds that is not allowed. The same problem may occur as
    /// often as in the stored HTML.
    /// </summary>
    public IReadOnlyList<string> FindNewProblems(string html, string storedHtml = null)
    {
        if (html == storedHtml)
            return [];

        var problems = CountProblems(html);
        if (problems.Count == 0)
            return [];

        var stored = CountProblems(storedHtml);
        return problems
            .Where(x => x.Key == TooDeep || x.Value > stored.GetValueOrDefault(x.Key))
            .Select(x => x.Key.Length <= MaxDescription ? x.Key : x.Key[..MaxDescription] + "...")
            .ToList();
    }

    // A browser reads the same text in different ways, depending on where it is used:
    // inside the page that the server sends, and through the template element that Blazor
    // uses. A "tr" alone, for example, is dropped in a page and stays in a template, and a
    // "body" tag adds its attributes to the body of a whole page.
    private Dictionary<string, int> CountProblems(string html)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(html))
            return result;

        // If this element is not found, the text ends inside a tag, a quote or a comment,
        // and would swallow a part of the page that follows it. The parser drops such a tag,
        // but the page may close it, so the tag is checked as if it were closed.
        var end = $"guard-{Guid.NewGuid():N}";
        var parser = new HtmlParser(new HtmlParserOptions { IsScripting = true });
        foreach (var closer in Closers)
        {
            CountProblems(parser, $"{html}{closer}<wbr id=\"{end}\">", end, result);
            if (closer == "" && !result.ContainsKey(NotClosed))
                break;
        }

        return result;
    }

    private void CountProblems(HtmlParser parser, string closed, string end, Dictionary<string, int> result)
    {
        foreach (var root in new INode[]
        {
            parser.ParseDocument($"{PageStart}<div>{closed}</div></body></html>"),
            ParseAsTemplate(parser, closed)
        })
        {
            foreach (var (problem, count) in CountProblems(root, end))
                result[problem] = Math.Max(result.GetValueOrDefault(problem), count);
        }
    }

    private static INode ParseAsTemplate(HtmlParser parser, string html)
    {
        // An end tag in the text would end this template, but not the one of Blazor
        if (!html.Contains("</template", StringComparison.OrdinalIgnoreCase))
            return ((IHtmlTemplateElement)parser.ParseDocument($"{PageStart}<template>{html}").QuerySelector("template")).Content;

        // Exact, but very slow for a long text
        var empty = parser.ParseDocument("");
        var result = empty.CreateDocumentFragment();
        foreach (var node in parser.ParseFragment(html, empty.CreateElement("template")).ToArray())
            result.AppendChild(node);
        return result;
    }

    private Dictionary<string, int> CountProblems(INode root, string endId)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        void Add(string problem)
        {
            // The id is a new one each time, and the same problem needs the same text
            problem = problem.Replace(endId, "end");
            result[problem] = result.GetValueOrDefault(problem) + 1;
        }

        // A stack instead of recursion, so that deep nesting cannot stop the application
        var endFound = false;
        var nodes = new Stack<(INode Node, int Depth)>();
        nodes.Push((root, 0));
        while (nodes.TryPop(out var item))
        {
            var (node, depth) = item;
            if (depth > MaxDepth)
                return new() { [TooDeep] = 1 };

            if (node is IElement element)
            {
                if (element.Id == endId && element.LocalName == "wbr")
                {
                    endFound = true;
                    continue;
                }

                // The three elements of the page around the text. A tag in the text only
                // adds attributes to them.
                var isPage = root is IDocument && element.LocalName is "html" or "head" or "body"
                    && element.NamespaceUri == NamespaceNames.HtmlUri;
                if (!isPage && !IsAllowed(element))
                {
                    if (IsTooDeep(element))
                        return new() { [TooDeep] = 1 };
                    Add($"element {element.OuterHtml}");
                    continue;
                }

                foreach (var attribute in element.Attributes)
                {
                    if (isPage || !IsAllowed(element.LocalName, attribute))
                        Add($"{element.LocalName}|{attribute.Name}|{attribute.Value}");
                }
            }
            else if (node is IComment comment)
            {
                Add($"comment {comment.Data}");
            }

            foreach (var child in node.ChildNodes)
                nodes.Push((child, depth + 1));
        }

        if (!endFound)
            Add(NotClosed);
        return result;
    }

    private bool IsAllowed(IElement element)
    {
        if (element.NamespaceUri != NamespaceNames.HtmlUri || !Elements.Contains(element.LocalName))
            return false;

        return element.LocalName != "iframe"
            || (Uri.TryCreate(element.GetAttribute("src"), UriKind.Absolute, out var address)
                && address.Scheme == Uri.UriSchemeHttps
                && address.IsDefaultPort
                && address.UserInfo.Length == 0
                && options.CurrentValue.GetAllowedFrameHosts().Contains(address.Host, StringComparer.OrdinalIgnoreCase));
    }

    private static bool IsAllowed(string element, IAttr attribute)
    {
        var name = attribute.Name;
        if (!CommonAttributes.Contains(name)
            && !name.StartsWith("aria-", StringComparison.Ordinal)
            && !(ElementAttributes.TryGetValue(element, out var allowed) && allowed.Contains(name)))
            return false;

        if (!AddressAttributes.Contains(name))
            return true;

        // Each candidate of a srcset is an address and a size
        return name == "srcset"
            ? attribute.Value.Split([',', ' ', '\t', '\r', '\n', '\f']).All(x => IsAllowedAddress(x, false))
            : IsAllowedAddress(attribute.Value, element == "img" && name == "src");
    }

    private static bool IsAllowedAddress(string value, bool imageData)
    {
        // Browsers ignore some of these characters, also inside "javascript:"
        var address = string.Concat(value.Where(x => !char.IsWhiteSpace(x) && !char.IsControl(x))).ToLowerInvariant();

        var colon = address.IndexOf(':');
        var path = address.AsSpan().IndexOfAny('/', '?', '#');
        if (colon < 0 || (path >= 0 && path < colon))
            return true;

        if (Schemes.Contains(address[..colon]))
            return true;

        return imageData && ImageData.Any(x =>
            address.StartsWith(x, StringComparison.Ordinal)
            && address.Length > x.Length
            && address[x.Length] is ';' or ',');
    }

    // OuterHtml is recursive
    private static bool IsTooDeep(IElement element)
    {
        var nodes = new Stack<(INode Node, int Depth)>();
        nodes.Push((element, 0));
        while (nodes.TryPop(out var item))
        {
            if (item.Depth > MaxDepth)
                return true;
            foreach (var child in item.Node.ChildNodes)
                nodes.Push((child, item.Depth + 1));
        }

        return false;
    }

    private static Dictionary<string, HashSet<string>> CreateElementAttributes()
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Allow(string elements, string attributes)
        {
            foreach (var element in elements.Split(' '))
            {
                if (!result.TryGetValue(element, out var set))
                    result[element] = set = new HashSet<string>(StringComparer.Ordinal);
                set.UnionWith(attributes.Split(' '));
            }
        }

        Allow("a", "href target rel name");
        Allow("img source video audio track", "src srcset sizes media type alt loading controls poster kind srclang label");
        Allow("iframe", "src allow allowfullscreen frameborder loading");
        Allow("table caption colgroup col thead tbody tfoot tr th td", "colspan rowspan scope border cellpadding cellspacing bgcolor");
        Allow("font", "color face size");
        Allow("ol li", "start type value");
        Allow("details", "open");
        Allow("time del ins", "datetime");
        Allow("blockquote q", "cite");
        return result;
    }

    private static HashSet<string> Set(string values) => new(values.Split(' '), StringComparer.Ordinal);
}
