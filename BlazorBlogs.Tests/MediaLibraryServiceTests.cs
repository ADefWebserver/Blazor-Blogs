using BlazorBlogs.Data;
using BlazorBlogs.Data.Models;
using BlazorBlogs.Mcp;
using BlazorBlogs.Tests.Support;
using Microsoft.EntityFrameworkCore;

namespace BlazorBlogs.Tests;

public sealed class MediaLibraryServiceTests
{
    [Fact]
    public async Task FoldersAndImages_AreListedFoldersFirst()
    {
        await using var site = new MediaSite();

        var folder = site.Media.CreateFolder(null, " Trip 2026 ");
        var inner = site.Media.CreateFolder(folder, "beach");
        var image = await site.SaveAsync("a.png", TestFiles.Png);
        var innerImage = await site.SaveAsync("b.png", TestFiles.Png, inner);

        Assert.Equal("uploads/Trip 2026", folder);
        Assert.Equal("uploads/Trip 2026/beach", inner);
        Assert.Equal("uploads/Trip 2026/beach/b.png", innerImage);
        Assert.Equal([(folder, true), (image, false)], site.Media.List("").Items.Select(x => (x.Path, x.IsFolder)));
        Assert.Equal([innerImage], site.Media.ListFiles(folder).Select(x => x.Path));
        Assert.Equal(TestFiles.Png.Length, site.Media.ListFiles(image).Single().Size);
        Assert.Equal(site.Media.List("").Items, site.Media.List("uploads/").Items);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("uploads/..")]
    [InlineData("uploads/../themes")]
    [InlineData("uploads/trip/../../themes")]
    [InlineData("uploads\\..\\themes")]
    [InlineData("themes/x")]
    [InlineData("Uploads")]
    [InlineData("/uploads")]
    [InlineData("C:/Windows")]
    [InlineData("//server/share")]
    [InlineData("uploads//x")]
    [InlineData("uploads/C:x")]
    [InlineData("uploads/x:stream")]
    [InlineData("uploads/...")]
    [InlineData("uploads/. .")]
    [InlineData("uploads/x\0.png")]
    public async Task APathOutsideTheLibrary_IsRefusedEverywhere(string path)
    {
        await using var site = new MediaSite();

        AssertRefused(() => site.Media.List(path));
        AssertRefused(() => site.Media.ListFiles(path));
        AssertRefused(() => site.Media.CreateFolder(path, "x"));
        AssertRefused(() => site.Media.Delete(path));
        await Assert.ThrowsAsync<McpToolException>(() => site.Media.FindUsageAsync(path, default));
        await Assert.ThrowsAsync<McpToolException>(() => site.SaveAsync("a.png", TestFiles.Png, path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("..")]
    [InlineData(".hidden")]
    [InlineData("dot.")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("a#b")]
    [InlineData("100%")]
    [InlineData("a\nb")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    public async Task ABadFolderName_IsRefused(string? name)
    {
        await using var site = new MediaSite();

        AssertRefused(() => site.Media.CreateFolder("", name));
        Assert.Empty(site.Media.List("").Items);
    }

    [Fact]
    public async Task AFolderThatExists_IsNotCreatedAgain()
    {
        await using var site = new MediaSite();
        site.Media.CreateFolder("", "trip");

        Assert.Equal("conflict", Assert.Throws<McpToolException>(() => site.Media.CreateFolder("", "trip")).Code);
        Assert.Throws<KeyNotFoundException>(() => site.Media.CreateFolder("uploads/other", "x"));
        Assert.Throws<KeyNotFoundException>(() => site.Media.List("uploads/other"));
        Assert.Throws<KeyNotFoundException>(() => site.Media.Delete("uploads/other"));
        AssertRefused(() => site.Media.Delete("uploads"));
    }

    [Fact]
    public async Task ADeletion_SeesEverythingInTheFolderAndCanBeStopped()
    {
        await using var site = new MediaSite();
        site.Media.CreateFolder("", "trip");
        site.Media.CreateFolder("uploads/trip", "empty");
        await site.SaveAsync("a.png", TestFiles.Png, "uploads/trip");
        string[] seen = [];

        Assert.Throws<InvalidOperationException>(() => site.Media.Delete("uploads/trip", entries =>
        {
            seen = entries.Select(x => x.Path).ToArray();
            throw new InvalidOperationException();
        }));
        var kept = site.Media.ListEntries("uploads/trip");
        // The failed deletion must not keep the next change waiting
        site.Media.Delete("uploads/trip");

        Assert.Equal(["uploads/trip/a.png", "uploads/trip/empty"], seen);
        Assert.Equal(seen, kept.Select(x => x.Path));
        Assert.Empty(site.Media.List("").Items);
    }

    [Fact]
    public async Task ALink_IsNeverFollowed()
    {
        await using var site = new MediaSite();
        var outside = Directory.CreateDirectory(Path.Combine(site.Root, "outside"));
        await File.WriteAllTextAsync(Path.Combine(outside.FullName, "secret.txt"), "x");
        site.Media.CreateFolder("", "trip");
        if (!await site.TryLinkAsync("trip/link", outside.FullName))
            return;

        AssertRefused(() => site.Media.List("uploads/trip/link"));
        AssertRefused(() => site.Media.Delete("uploads/trip/link/secret.txt"));
        Assert.Empty(site.Media.List("uploads/trip").Items);
        Assert.Empty(site.Media.ListFiles("uploads/trip"));
        site.Media.Delete("uploads/trip");

        Assert.True(File.Exists(Path.Combine(outside.FullName, "secret.txt")));
    }

    [Theory]
    [InlineData("a.png", nameof(TestFiles.Png), "uploads/a.png")]
    [InlineData("a.JPG", nameof(TestFiles.Jpeg), "uploads/a.jpg")]
    [InlineData("a.jpeg", nameof(TestFiles.Jpeg), "uploads/a.jpeg")]
    [InlineData("a.gif", nameof(TestFiles.Gif), "uploads/a.gif")]
    [InlineData("a.webp", nameof(TestFiles.Webp), "uploads/a.webp")]
    [InlineData("C:\\pictures\\My photo #1.png", nameof(TestFiles.Png), "uploads/My photo -1.png")]
    [InlineData("../../x.png", nameof(TestFiles.Png), "uploads/x.png")]
    [InlineData("...png", nameof(TestFiles.Png), "uploads/image.png")]
    public async Task AnImage_IsStoredWithASafeName(string name, string content, string path)
    {
        await using var site = new MediaSite();

        Assert.Equal(path, await site.SaveAsync(name, TestFiles.Get(content)));
        Assert.Equal(TestFiles.Get(content), await File.ReadAllBytesAsync(Path.Combine(site.Uploads, path["uploads/".Length..])));
    }

    [Theory]
    [InlineData("a.png", nameof(TestFiles.Jpeg))]
    [InlineData("a.html", nameof(TestFiles.Png))]
    [InlineData("a", nameof(TestFiles.Png))]
    [InlineData("a.svg", nameof(TestFiles.Svg))]
    [InlineData("a.png", nameof(TestFiles.Svg))]
    [InlineData("a.png", nameof(TestFiles.Empty))]
    public async Task AFileThatIsNoImage_IsRefused(string name, string content)
    {
        await using var site = new MediaSite();

        await Assert.ThrowsAsync<McpToolException>(() => site.SaveAsync(name, TestFiles.Get(content)));

        Assert.Empty(site.Media.List("").Items);
    }

    [Fact]
    public async Task TheSameName_NeverReplacesAFile()
    {
        await using var site = new MediaSite();
        var second = TestFiles.Png.Append((byte)1).ToArray();

        var paths = new[]
        {
            await site.SaveAsync("beach.png", TestFiles.Png),
            await site.SaveAsync("beach.png", second),
            await site.SaveAsync("beach.png", second)
        };

        Assert.Equal(["uploads/beach.png", "uploads/beach-2.png", "uploads/beach-3.png"], paths);
        Assert.Equal(TestFiles.Png, await File.ReadAllBytesAsync(Path.Combine(site.Uploads, "beach.png")));
    }

    [Fact]
    public async Task AnImageThatIsTooLarge_LeavesNothingBehind()
    {
        await using var site = new MediaSite();
        var large = new byte[MediaLibraryService.MaxImageBytes + 1];
        TestFiles.Png.CopyTo(large, 0);

        await Assert.ThrowsAsync<McpToolException>(() => site.SaveAsync("a.png", large));

        Assert.Empty(site.Media.List("").Items);
        Assert.Equal("uploads/a.png", await site.SaveAsync("a.png", large[..^1]));
    }

    [Fact]
    public async Task Usage_IsFoundHoweverThePathIsWritten()
    {
        await using var site = new MediaSite();
        site.Media.CreateFolder("", "My trip");
        var image = await site.SaveAsync("sea & sand.png", TestFiles.Png, "uploads/My trip");
        site.Context.AddRange(
            Post(1, "<img src=\"uploads/My trip/sea & sand.png\">", ""),
            Post(2, "", "<img src=\"uploads/My%20trip/sea%20%26%20sand.png\">"),
            Post(3, "<img src=\"uploads/My trip/sea &amp; sand.png\">", ""),
            Post(4, "<img src=\"uploads/My trip 2/sea.png\">", ""),
            new Newsletters { Id = 5, NewsletterTitle = "", NewsletterContent = "<img src=\"uploads/My trip/sea &amp; sand.png\">" },
            new Settings { SettingName = "ApplicationLogo", SettingValue = image },
            new Settings { SettingName = "Other", SettingValue = image });
        await site.Context.SaveChangesAsync();

        var file = await site.Media.FindUsageAsync(image, default);
        var folder = await site.Media.FindUsageAsync("uploads/My trip", default);
        var unused = await site.Media.FindUsageAsync("uploads/none.png", default);

        foreach (var usage in new[] { file, folder })
        {
            Assert.Equal([1, 2, 3], usage.PostIds);
            Assert.Equal([5], usage.NewsletterIds);
            Assert.True(usage.UsedAsLogo);
            Assert.False(usage.UsedInHeader);
        }
        Assert.False(unused.IsUsed);
    }

    private static Blogs Post(int id, string content, string summary) => new()
    {
        BlogId = id,
        BlogTitle = "",
        BlogContent = content,
        BlogSummary = summary,
        BlogUserName = ""
    };

    private static void AssertRefused(Action action) =>
        Assert.Equal("validation_failed", Assert.Throws<McpToolException>(action).Code);

    private sealed class MediaSite : IAsyncDisposable
    {
        public MediaSite()
        {
            Root = Path.Combine(Path.GetTempPath(), "blazorblogs-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Context = new BlazorBlogsContext(new DbContextOptionsBuilder<BlazorBlogsContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N")).Options);
            Media = new MediaLibraryService(TestPaths.Create(Root), Context);
        }

        public string Root { get; }
        public string Uploads => Path.Combine(Root, "content", "public", "uploads");
        public BlazorBlogsContext Context { get; }
        public MediaLibraryService Media { get; }

        public Task<string> SaveAsync(string name, byte[] content, string folder = "") =>
            Media.SaveImageAsync(new MemoryStream(content), name, folder, default);

        /// <summary>Makes a folder link, which Windows allows without special rights as a junction.</summary>
        public async Task<bool> TryLinkAsync(string path, string target)
        {
            var link = Path.Combine(Uploads, path.Replace('/', Path.DirectorySeparatorChar));
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(link, target);
                return true;
            }

            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "cmd.exe", ["/c", "mklink", "/J", link, target]) { CreateNoWindow = true, RedirectStandardOutput = true });
            await process!.WaitForExitAsync();
            return process.ExitCode == 0;
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            Directory.Delete(Root, true);
        }
    }
}
