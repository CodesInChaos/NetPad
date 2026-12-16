using NetPad.Common;
using NetPad.DotNet;
using NetPad.DotNet.References;

namespace NetPad.Runtime.Tests.DotNet.References;

public class AssemblyFolderReferenceTests
{
    [Theory]
    [InlineData("/projects/app/bin/Debug/net10.0", "net10.0")]
    [InlineData("/projects/app/publish/", "publish")]
    [InlineData("/", "/")]
    public void Title_IsTheNameOfTheFolder(string folderPath, string expectedTitle)
    {
        Assert.Equal(expectedTitle, new AssemblyFolderReference(folderPath).Title);
    }

    [Fact]
    public void SerializesAmongAScriptsReferences_AndComesBackTheSame()
    {
        // The way a script keeps its references: a list of the base type
        Reference[] references =
        [
            new AssemblyFolderReference("/projects/app/bin/Debug/net10.0"),
            new AssemblyFileReference("/projects/app/bin/Debug/net10.0/App.dll")
        ];

        var json = JsonSerializer.Serialize(references);
        var deserialized = JsonSerializer.Deserialize<Reference[]>(json);

        Assert.Contains("\"discriminator\":\"AssemblyFolderReference\"", json.Replace(" ", ""));
        Assert.NotNull(deserialized);
        var folderReference = Assert.IsType<AssemblyFolderReference>(deserialized[0]);
        Assert.Equal("/projects/app/bin/Debug/net10.0", folderReference.FolderPath);
        Assert.Equal("net10.0", folderReference.Title);
        Assert.IsType<AssemblyFileReference>(deserialized[1]);
    }

    [Fact]
    public void Equals_GoesByFolderPath()
    {
        var reference = new AssemblyFolderReference("/a/b");

        Assert.Equal(reference, new AssemblyFolderReference("/a/b"));
        Assert.Equal(reference, new AssemblyFolderReference("/a/b/"));
        Assert.Equal("/a/b", new AssemblyFolderReference("/a/b/").FolderPath);
        Assert.Equal(reference.GetHashCode(), new AssemblyFolderReference("/a/b").GetHashCode());
        Assert.NotEqual(reference, new AssemblyFolderReference("/a/c"));
        Assert.NotEqual<Reference>(reference, new AssemblyFileReference("/a/b"));
        Assert.Equal("b: /a/b", reference.ToString());
    }
}
