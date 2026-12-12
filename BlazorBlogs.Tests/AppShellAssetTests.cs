using System.Text.RegularExpressions;

namespace BlazorBlogs.Tests;

public sealed class AppShellAssetTests
{
    // Local stylesheets must go through @Assets[...] so each release gets a fingerprinted URL.
    // A plain href lets browsers keep the previous release's copy after an upgrade; for the
    // scoped CSS bundle that breaks the whole layout, because the new markup carries new
    // b-xxxxxxxxxx scope attributes that the cached file does not know.
    [Theory]
    [InlineData("app.css")]
    [InlineData("BlazorBlogs.styles.css")]
    public void LocalStylesheet_IsFingerprinted(string stylesheet)
    {
        var appRazor = File.ReadAllText(Path.Combine(
            FindRepositoryRoot(), "BlazorBlogs", "Components", "App.razor"));

        Assert.Contains($"href=\"@Assets[\"{stylesheet}\"]\"", appRazor);
        Assert.DoesNotMatch(
            new Regex($"href=\"{Regex.Escape(stylesheet)}\"", RegexOptions.CultureInvariant),
            appRazor);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "BlazorBlogs.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Repository root not found.");
    }
}
