using System.Diagnostics;
using BlazorBlogs.Data;
using BlazorBlogs.Mcp;
using Microsoft.Extensions.Options;

namespace BlazorBlogs.Tests;

public sealed class HtmlContentGuardTests
{
    private const string Pixel = "iVBORw0KGgo=";

    [Theory]
    [InlineData("Just text & an ampersand, 1 < 2")]
    [InlineData("<h2 id=\"a\" class='b'>T</h2><p style=\"color:red\">x<br>y <b>b</b> <i>i</i> <u>u</u> <tt>t</tt></p>")]
    [InlineData("<P ALIGN=center>Upper <STRONG>case</STRONG></P>")]
    [InlineData("<a href=\"https://example.com/a?b=c:d\" target=\"_blank\" rel=\"noopener\">x</a>")]
    [InlineData("<a href=\"/ViewBlogPost/4#top\">x</a> <a href=\"mailto:a@example.com\">m</a> <a href=\"tel:+1\">t</a> <a name=\"n\">n</a>")]
    [InlineData("<a href=\"page?time=10:30\">x</a>")]
    [InlineData("<img src=\"uploads/trip/beach.png\" alt=\"Beach\" width=\"200\" loading=\"lazy\">")]
    [InlineData("<img src=\"data:image/png;base64," + Pixel + "\"><img src='data:image/webp;base64," + Pixel + "'>")]
    [InlineData("<img srcset=\"a.png 1x, https://example.com/b.png 2x\" sizes=\"100vw\" src=\"a.png\">")]
    [InlineData("<picture><source srcset=\"a.webp\" type=\"image/webp\" media=\"(min-width: 1px)\"><img src=\"a.png\"></picture>")]
    [InlineData("<video controls poster=\"p.png\" src=\"v.mp4\"><track kind=\"captions\" srclang=\"en\" label=\"English\" src=\"c.vtt\"></video>")]
    [InlineData("<table border=1 cellpadding=2><colgroup><col></colgroup><thead><tr><th scope=\"col\">a</th></tr></thead><tbody><tr><td colspan=\"2\" bgcolor=\"#fff\">b</td></tr></tbody></table>")]
    [InlineData("<ol start=\"3\" type=\"a\"><li value=\"5\">x</li></ol><details open><summary>s</summary>d</details>")]
    [InlineData("<blockquote cite=\"https://example.com\">q</blockquote><time datetime=\"2027-01-01\">t</time><font color=red face=Arial size=2>f</font>")]
    [InlineData("<div role=\"note\" aria-label=\"x\" lang=\"de\" dir=\"ltr\">x</div>")]
    [InlineData("<iframe src=\"https://www.youtube-nocookie.com/embed/abc\" allow=\"autoplay\" allowfullscreen frameborder=\"0\" width=\"560\"></iframe>")]
    [InlineData("<p>Not closed <b>but harmless")]
    public void AllowedHtml_HasNoProblems(string html) => Assert.Empty(Find(html));

    [Theory]
    // Elements that are not on the list, without being named
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<ScRiPt src=//evil.example></ScRiPt>")]
    [InlineData("<style>a{}</style>")]
    [InlineData("<svg onload=alert(1)></svg>")]
    [InlineData("<svg><a><animate attributeName=href values=javascript:alert(1) /><text x=20 y=20>x</text></a></svg>")]
    [InlineData("<math><mtext><script>alert(1)</script></mtext></math>")]
    [InlineData("<template><img src=x onerror=alert(1)></template>")]
    [InlineData("<noscript><p title=\"</noscript><img src=x onerror=alert(1)>\"></noscript>")]
    [InlineData("<object data=x></object>")]
    [InlineData("<embed src=x>")]
    [InlineData("<form action=/api/assistants/requests><button>x</button></form>")]
    [InlineData("<input autofocus>")]
    [InlineData("<base href=//evil.example>")]
    [InlineData("<meta http-equiv=refresh content=\"0;url=//evil.example\">")]
    [InlineData("<link rel=stylesheet href=//evil.example>")]
    [InlineData("<custom-element>x</custom-element>")]
    [InlineData("<!-- comment -->")]
    // Attributes
    [InlineData("<img src=x onerror=alert(1)>")]
    [InlineData("<IMG SRC=x OnErRoR=alert(1)>")]
    [InlineData("<img src=x/onerror=alert(1) onerror=alert(1)>")]
    [InlineData("<p onclick=\"x()\">a</p>")]
    [InlineData("<p formaction=x>a</p>")]
    [InlineData("<div data-x=1>a</div>")]
    [InlineData("<p href=\"https://example.com\">a</p>")]
    [InlineData("<a srcset=\"a.png\">a</a>")]
    // Addresses
    [InlineData("<a href=\"javascript:alert(1)\">x</a>")]
    [InlineData("<a href=\"JaVaScRiPt:alert(1)\">x</a>")]
    [InlineData("<a href=\" \u0001javascript:alert(1)\">x</a>")]
    [InlineData("<a href=\"java\tscr\nipt:alert(1)\">x</a>")]
    [InlineData("<a href=\"&#106;avascript&colon;alert(1)\">x</a>")]
    [InlineData("<a href=\"java&Tab;script&#58;alert(1)\">x</a>")]
    [InlineData("<a href=\"vbscript:x\">x</a>")]
    [InlineData("<a href=\"data:text/html,<script>alert(1)</script>\">x</a>")]
    [InlineData("<a href=\"data:image/png;base64,AA\">x</a>")]
    [InlineData("<img src=\"data:image/svg+xml;base64,AA\">")]
    [InlineData("<img src=\"data:image/pngx,AA\">")]
    [InlineData("<img srcset=\"a.png 1x, javascript:alert(1) 2x\">")]
    [InlineData("<video poster=\"javascript:alert(1)\"></video>")]
    [InlineData("<blockquote cite=\"javascript:alert(1)\">x</blockquote>")]
    // Frames
    [InlineData("<iframe src=\"https://evil.example/\"></iframe>")]
    [InlineData("<iframe src=\"http://www.youtube.com/embed/a\"></iframe>")]
    [InlineData("<iframe src=\"//www.youtube.com/embed/a\"></iframe>")]
    [InlineData("<iframe src=\"https://www.youtube.com.evil.example/\"></iframe>")]
    [InlineData("<iframe src=\"https://www.youtube.com@evil.example/\"></iframe>")]
    [InlineData("<iframe srcdoc=\"<script>alert(1)</script>\"></iframe>")]
    [InlineData("<iframe src=\"https://www.youtube.com/embed/a\" srcdoc=\"<script>alert(1)</script>\"></iframe>")]
    // Dropped in a template, but not in the page that the server sends
    [InlineData("<body onload=alert(1)>")]
    [InlineData("x</div></div><body onpageshow=alert(1)><div>")]
    [InlineData("<html onclick=alert(1)>")]
    // Ends inside a tag: the page that follows would close it
    [InlineData("<img src=x onerror=alert(1) ")]
    [InlineData("<img src=x onerror=alert(1) title=\"")]
    [InlineData("text <a title='")]
    [InlineData("text <!-- ")]
    public void AnythingElse_IsAProblem(string html)
    {
        Assert.NotEmpty(Find(html));
        Assert.NotEmpty(Find($"<p>Text before</p>{html}"));
    }

    // A page drops these, but the template element that Blazor uses keeps them
    [Theory]
    [InlineData("<tr onmouseover=alert(1)><td>x")]
    [InlineData("<td onmouseover=alert(1)>x</td>")]
    [InlineData("<caption onclick=alert(1)>x</caption>")]
    [InlineData("x</template><tr onmouseover=alert(1)><td>x")]
    public void TablePartsWithoutATable_AreChecked(string html) => Assert.NotEmpty(Find(html));

    [Theory]
    [InlineData("x <a title=\"")]
    [InlineData("x <a title='")]
    [InlineData("x <!-- ")]
    public void AnOldOpenTag_HidesNothingNew(string stored)
    {
        Assert.NotEmpty(Find("<img src=x onerror=alert(1)>" + stored, stored));
        foreach (var end in new[] { "", "'", "\"", " title='", " title=\"" })
            Assert.NotEmpty(Find("x <img src=x onerror=alert(1)" + end, stored));
    }

    [Fact]
    public void AProblem_NamesTheElementOrTheAttribute()
    {
        Assert.Contains("element <script>alert(1)</script>", Find("<script>alert(1)</script>"));
        Assert.Contains("img|onerror|alert(1)", Find("<img src=\"x\" onerror=\"alert(1)\">"));
        Assert.All(Find($"<script>{new string('x', 5000)}</script>"), x => Assert.InRange(x.Length, 1, 203));
    }

    [Fact]
    public void OldProblems_MayStay()
    {
        const string stored = "<p>Helo</p><script>track()</script><p onclick=\"x()\">a</p><!-- more -->";

        Assert.Empty(Find(stored, stored));
        Assert.Empty(Find(stored.Replace("Helo", "Hello"), stored));
        Assert.Empty(Find("<p>Hello</p>", stored));
    }

    [Fact]
    public void NewProblems_MayNotBeAddedToOldOnes()
    {
        const string stored = "<p>Helo</p><script>track()</script>";

        Assert.NotEmpty(Find(stored + "<script>track()</script>", stored));
        Assert.NotEmpty(Find(stored.Replace("track()", "steal()"), stored));
        Assert.NotEmpty(Find(stored + "<p onclick=\"x()\">a</p>", stored));
    }

    [Theory]
    [InlineData("x <a title=\"")]
    [InlineData("x <a title='")]
    [InlineData("x <!-- ")]
    [InlineData("<b><p><table><td><script>a</script>")]
    [InlineData("</div></p><tr><td onclick=x>")]
    public void EveryStoredText_PassesUnchanged(string html) => Assert.Empty(Find(html, html));

    [Fact]
    public void OtherFrameHosts_CanBeConfigured()
    {
        const string html = "<iframe src=\"https://videos.example/1\"></iframe>";

        Assert.NotEmpty(Find(html));
        Assert.Empty(Guard(new McpOptions { AllowedFrameHosts = ["videos.example"] }).FindNewProblems(html));
        Assert.NotEmpty(Guard(new McpOptions { AllowedFrameHosts = ["videos.example"] })
            .FindNewProblems("<iframe src=\"https://www.youtube.com/embed/a\"></iframe>"));
    }

    [Theory]
    [InlineData("<div>", "")]
    [InlineData("<b>", "")]
    [InlineData("<form>", "")]
    [InlineData("<svg><g>", "")]
    [InlineData("<object>", "</object>")]
    public void DeepNesting_IsRefusedAndStopsNothing(string start, string end)
    {
        const int depth = 10_000;
        var html = string.Concat(Enumerable.Repeat(start, depth)) + string.Concat(Enumerable.Repeat(end, depth - 1)) + "<p>x</p>";

        Assert.NotEmpty(Find(html));
        Assert.NotEmpty(Find(html + "<p>y</p>", html));
        Assert.Empty(Find(html, html));
    }

    [Fact]
    public void ALongPost_IsCheckedQuickly()
    {
        var html = string.Concat(Enumerable.Repeat("<p>Some <b>text</b> with a <a href=\"/x\">link</a>.</p>", 5000));
        var watch = Stopwatch.StartNew();

        Assert.Empty(Find(html + "<p>End</p>", html));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void NoText_IsFine(string? html) => Assert.Empty(Find(html));

    private static IReadOnlyList<string> Find(string? html, string? stored = null) =>
        Guard(new McpOptions()).FindNewProblems(html, stored);

    private static HtmlContentGuard Guard(McpOptions options) => new(new FixedOptions(options));

    private sealed class FixedOptions(McpOptions value) : IOptionsMonitor<McpOptions>
    {
        public McpOptions CurrentValue => value;
        public McpOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<McpOptions, string?> listener) => null;
    }
}
