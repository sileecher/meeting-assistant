using System.Reflection.PortableExecutable;
using System.Text;
using System.Xml.Linq;
using MeetingAssistant.Core.Localization;
using Xunit;

namespace MeetingAssistant.Tests;

public sealed class BrandingIntegrationTests
{
    private static string Root
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MeetingAssistant.sln"))) directory = directory.Parent;
            return directory?.FullName ?? throw new DirectoryNotFoundException("Repository root was not found.");
        }
    }

    [Fact]
    public void OriginalBrandingAssetsHaveRequiredDimensionsAndTransparency()
    {
        var directory = Path.Combine(Root, "src/MeetingAssistant.Wpf/Assets/Branding");
        foreach (var name in new[] { "logo.svg", "logo-light.svg", "logo-dark.svg", "Logo.xaml", "app.ico" }) Assert.True(File.Exists(Path.Combine(directory, name)), name);
        foreach (var size in new[] { 128, 256, 512 })
        {
            var png = File.ReadAllBytes(Path.Combine(directory, $"app-icon-{size}.png"));
            Assert.Equal(size, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)));
            Assert.Equal(size, System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
            Assert.Equal(6, png[25]); // RGBA PNG.
            using var imageStream = new MemoryStream(png);
            var decoder = new System.Windows.Media.Imaging.PngBitmapDecoder(imageStream, System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            var pixels = new System.Windows.Media.Imaging.FormatConvertedBitmap(decoder.Frames[0], System.Windows.Media.PixelFormats.Bgra32, null, 0);
            var corner = new byte[4];
            pixels.CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), corner, 4, 0);
            Assert.Equal(0, corner[3]);
        }
        using var resources = typeof(MeetingAssistant.Wpf.ViewModels.MainViewModel).Assembly.GetManifestResourceStream("MeetingAssistant.g.resources")!;
        using var reader = new System.Resources.ResourceReader(resources);
        var keys = reader.Cast<System.Collections.DictionaryEntry>().Select(e => e.Key.ToString()!.ToLowerInvariant()).ToArray();
        foreach (var name in new[] { "app.ico", "app-icon-128.png", "app-icon-256.png", "app-icon-512.png", "logo.baml" })
            Assert.Contains("assets/branding/" + name, keys);
    }

    [Fact]
    public void CompiledExecutableContainsAllSevenOriginalIconFrames()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var executable = Path.Combine(Root, "src/MeetingAssistant.Wpf/bin", configuration, "net10.0-windows/MeetingAssistant.exe");
        using var stream = File.OpenRead(executable);
        using var pe = new PEReader(stream);
        var rva = pe.PEHeaders.PEHeader!.ResourceTableDirectory.RelativeVirtualAddress;
        var resource = pe.GetSectionData(rva).GetContent().ToArray();
        int Find(int directory, int? identifier = null)
        {
            int count = BitConverter.ToUInt16(resource, directory + 12) + BitConverter.ToUInt16(resource, directory + 14);
            for (int i = 0; i < count; i++)
            {
                int offset = directory + 16 + i * 8;
                uint name = BitConverter.ToUInt32(resource, offset);
                if (identifier is null || name == identifier) return (int)(BitConverter.ToUInt32(resource, offset + 4) & 0x7fffffff);
            }
            throw new InvalidDataException("Required PE icon resource missing.");
        }
        byte[] Data(int entry)
        {
            int dataRva = BitConverter.ToInt32(resource, entry);
            int length = BitConverter.ToInt32(resource, entry + 4);
            return pe.GetSectionData(dataRva).GetContent(0, length).ToArray();
        }
        var group = Data(Find(Find(Find(0, 14))));
        Assert.Equal(7, BitConverter.ToUInt16(group, 4));
        var ico = File.ReadAllBytes(Path.Combine(Root, "src/MeetingAssistant.Wpf/Assets/Branding/app.ico"));
        Assert.Equal(7, BitConverter.ToUInt16(ico, 4));
        var sizes = new List<int>();
        for (int i = 0; i < 7; i++)
        {
            var groupOffset = 6 + i * 14; var icoOffset = 6 + i * 16;
            sizes.Add(group[groupOffset] == 0 ? 256 : group[groupOffset]);
            ushort id = BitConverter.ToUInt16(group, groupOffset + 12);
            var embedded = Data(Find(Find(Find(0, 3), id)));
            int length = BitConverter.ToInt32(ico, icoOffset + 8); int start = BitConverter.ToInt32(ico, icoOffset + 12);
            Assert.Equal(ico.AsSpan(start, length).ToArray(), embedded);
        }
        Assert.Equal(new[] { 16, 24, 32, 48, 64, 128, 256 }, sizes);
    }

    [Fact]
    public void AllWindowsUseBrandIconAndEveryDynamicTextKeyExistsInBothCatalogs()
    {
        var project = XDocument.Load(Path.Combine(Root, "src/MeetingAssistant.Wpf/MeetingAssistant.Wpf.csproj"));
        Assert.Contains(project.Descendants("ApplicationIcon"), x => x.Value.Replace('\\', '/') == "Assets/Branding/app.ico");
        var wpf = Path.Combine(Root, "src/MeetingAssistant.Wpf");
        var resources = Path.Combine(wpf, "Resources");
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        string[] PaletteKeys(string file) => XDocument.Load(Path.Combine(resources, file)).Root!.Elements()
            .Select(brush => brush.Attribute(xaml + "Key")!.Value).Order().ToArray();
        var brushKeys = PaletteKeys("Colors.xaml");
        Assert.Equal(brushKeys, PaletteKeys("Colors.Dark.xaml"));

        var views = Directory.GetFiles(Path.Combine(wpf, "Views"), "*.xaml");
        foreach (var file in views.Concat(Directory.GetFiles(resources, "*.xaml")))
        {
            var document = XDocument.Load(file);
            if (views.Contains(file))
                Assert.Contains("Assets/Branding/app.ico", document.Root!.Attribute("Icon")!.Value);
            const string prefix = "{DynamicResource ";
            foreach (var attribute in document.Descendants().Attributes().Where(a => a.Value.StartsWith(prefix, StringComparison.Ordinal)))
            {
                var key = attribute.Value[prefix.Length..^1];
                var property = attribute.Parent!.Attribute("Property")?.Value ?? attribute.Name.LocalName;
                if (property is "Background" or "Foreground" or "BorderBrush" or "TextElement.Foreground"
                    or "CaretBrush" or "Stroke" or "RowBackground" or "HorizontalGridLinesBrush")
                {
                    Assert.Contains(key, brushKeys);
                    continue;
                }
                Assert.False(string.IsNullOrWhiteSpace(AppText.Get(key, "tr-TR")));
                Assert.False(string.IsNullOrWhiteSpace(AppText.Get(key, "en-US")));
            }
        }
        foreach (var projectDirectory in new[] { "MeetingAssistant.Core", "MeetingAssistant.Wpf" })
            foreach (var file in Directory.GetFiles(Path.Combine(Root, "src", projectDirectory), "*.cs", SearchOption.AllDirectories).Where(p => !p.Contains("\\obj\\") && !p.Contains("\\bin\\")))
                foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(file), "AppText\\.(?:Get|Format)\\(\"([^\"]+)\"(?=\\s*[,\\)])"))
                {
                    Assert.False(string.IsNullOrWhiteSpace(AppText.Get(match.Groups[1].Value, "tr-TR")));
                    Assert.False(string.IsNullOrWhiteSpace(AppText.Get(match.Groups[1].Value, "en-US")));
                }
    }
}
