using System.IO.Compression;
using System.Text;

namespace BlazorBlogs.Tests.Support;

/// <summary>Small files for uploads. The images have a real beginning, but no picture.</summary>
internal static class TestFiles
{
    public static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 1, 2, 3];
    public static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 16, 1, 2, 3, 4, 5, 6, 7];
    public static readonly byte[] Gif = Encoding.ASCII.GetBytes("GIF89a and some more");
    public static readonly byte[] Webp = Encoding.ASCII.GetBytes("RIFF1234WEBPVP8 ");
    public static readonly byte[] Svg = Encoding.ASCII.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>");
    public static readonly byte[] Empty = [];

    public static byte[] Get(string name) => name switch
    {
        nameof(Png) => Png,
        nameof(Jpeg) => Jpeg,
        nameof(Gif) => Gif,
        nameof(Webp) => Webp,
        nameof(Svg) => Svg,
        _ => Empty
    };

    public static byte[] Theme(string slug = "example") => Zip(
        ("theme.json", $$"""{"name":"Example","slug":"{{slug}}","version":"1.0.0","stylesheet":"theme.css","assets":[]}"""),
        ("theme.css", "body { color: #123456; }"));

    public static byte[] Zip(params (string Name, string Content)[] files)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(content);
            }
        }

        return stream.ToArray();
    }
}
