using System.Reflection;
using NetPad.Assemblies;
using NetPad.IO;

namespace NetPad.Runtime.Tests.Assemblies;

public class UnloadableAssemblyLoadContextTests : IDisposable
{
    private readonly string _tempDir;

    public UnloadableAssemblyLoadContextTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "NetPad_Tests", nameof(UnloadableAssemblyLoadContextTests),
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    [Fact]
    public void Constructor_Default_CreatesInstance()
    {
        using var context = new UnloadableAssemblyLoadContext();

        Assert.NotNull(context);
    }

    [Fact]
    public void Constructor_WithMainAssemblyPath_CreatesInstance()
    {
        var assemblyPath = typeof(UnloadableAssemblyLoadContext).Assembly.Location;
        using var context = new UnloadableAssemblyLoadContext(assemblyPath);

        Assert.NotNull(context);
    }

    [Fact]
    public void LoadFrom_AfterDispose_ThrowsInvalidOperationException()
    {
        var context = new UnloadableAssemblyLoadContext();
        context.Dispose();
        var assemblyBytes = File.ReadAllBytes(typeof(UnloadableAssemblyLoadContextTests).Assembly.Location);

        Assert.Throws<InvalidOperationException>(() => context.LoadFrom(assemblyBytes));
    }

    [Fact]
    public void Dispose_CanBeCalledMultipleTimes()
    {
        var context = new UnloadableAssemblyLoadContext();

        context.Dispose();
        context.Dispose(); // Should not throw
    }

    [Fact]
    public void UseProbing_ReturnsSameInstance_ForFluentChaining()
    {
        using var context = new UnloadableAssemblyLoadContext();

        var returned = context.UseProbing([]);

        Assert.Same(context, returned);
    }

    /// <summary>
    /// Copies a known assembly into a temp directory so probing can find it.
    /// Uses the NetPad.Runtime assembly since it's a dependency we know exists.
    /// </summary>
    private string CopyAssemblyToProbingDir(string subDir = "probe")
    {
        var probeDir = Path.Combine(_tempDir, subDir);
        Directory.CreateDirectory(probeDir);

        // Copy the runtime assembly into the probing directory
        var runtimeAssemblyPath = typeof(NetPad.Utilities.Try).Assembly.Location;
        var destPath = Path.Combine(probeDir, Path.GetFileName(runtimeAssemblyPath));
        File.Copy(runtimeAssemblyPath, destPath);

        return probeDir;
    }

    [Fact]
    public void Probing_FindsAssemblyInProbingDirectory()
    {
        var probeDir = CopyAssemblyToProbingDir();
        using var context = new UnloadableAssemblyLoadContext();
        context.UseProbing([probeDir]);

        var runtimeAssemblyName = typeof(NetPad.Utilities.Try).Assembly.GetName();
        var loaded = context.LoadFromAssemblyName(runtimeAssemblyName);

        Assert.NotNull(loaded);
        Assert.Equal(runtimeAssemblyName.Name, loaded.GetName().Name);
    }

    [Fact]
    public void Probing_SkipsNonExistentDirectories()
    {
        var probeDir = CopyAssemblyToProbingDir();
        var nonExistent = Path.Combine(_tempDir, "does_not_exist");
        using var context = new UnloadableAssemblyLoadContext();
        context.UseProbing([nonExistent, probeDir]);

        var runtimeAssemblyName = typeof(NetPad.Utilities.Try).Assembly.GetName();
        var loaded = context.LoadFromAssemblyName(runtimeAssemblyName);

        Assert.NotNull(loaded);
    }

    [Fact]
    public void Probing_SkipsNonAssemblyFiles()
    {
        var probeDir = CopyAssemblyToProbingDir();
        // Add a non-assembly file to the probing directory
        File.WriteAllText(Path.Combine(probeDir, "not-an-assembly.dll"), "this is not a dll");

        using var context = new UnloadableAssemblyLoadContext();
        context.UseProbing([probeDir]);

        // Should still find the real assembly without choking on the fake one
        var runtimeAssemblyName = typeof(NetPad.Utilities.Try).Assembly.GetName();
        var loaded = context.LoadFromAssemblyName(runtimeAssemblyName);

        Assert.NotNull(loaded);
    }

    [Fact]
    public void Probing_RespectsUseConditions_WhenConditionRejects()
    {
        var probeDir = CopyAssemblyToProbingDir();
        using var context = new UnloadableAssemblyLoadContext();
        context.UseProbing(
            [probeDir],
            [(_, _) => false]); // Reject all probed assemblies

        var runtimeAssemblyName = typeof(NetPad.Utilities.Try).Assembly.GetName();

        // Should fall through to the default load context since the condition rejected the probed assembly
        var loaded = context.LoadFromAssemblyName(runtimeAssemblyName);

        // Still loads (from default context), but the probing condition was evaluated
        Assert.NotNull(loaded);
    }

    [Fact]
    public void Probing_ConditionReceivesCorrectAssemblyName()
    {
        var probeDir = CopyAssemblyToProbingDir();
        AssemblyName? receivedName = null;

        using var context = new UnloadableAssemblyLoadContext();
        context.UseProbing(
            [probeDir],
            [(_, name) => { receivedName = name; return true; }]);

        var runtimeAssemblyName = typeof(NetPad.Utilities.Try).Assembly.GetName();
        context.LoadFromAssemblyName(runtimeAssemblyName);

        Assert.NotNull(receivedName);
        Assert.Equal(runtimeAssemblyName.Name, receivedName!.Name);
    }

    private string EmitAssembly(string relativePath, string assemblyName, string version)
    {
        return AssemblyTestHelper.EmitEmptyAssembly(Path.Combine(_tempDir, relativePath), assemblyName, version);
    }

    [Fact]
    public void DependencyFiles_AreLoadedAheadOfFilesInProbingPaths()
    {
        // An output directory can hold two files for one assembly: a platform-neutral one at the top and the one
        // for this platform in a sub-directory. Probing only sees the top one.
        EmitAssembly("output/Dep.dll", "Dep", "1.0.0.0");
        var forThisPlatform = EmitAssembly("output/runtimes/unix/lib/Dep.dll", "Dep", "1.0.0.0");

        using var context = new UnloadableAssemblyLoadContext();
        context.UseProbing([Path.Combine(_tempDir, "output")]);
        context.UseDependencyFiles([forThisPlatform]);

        var loaded = context.LoadFromAssemblyName(new AssemblyName("Dep"));

        Assert.Equal(forThisPlatform, loaded.Location);
    }

    [Fact]
    public void DependencyFiles_UseHighestVersion_WhenAnAssemblyIsListedMoreThanOnce()
    {
        var older = EmitAssembly("a/Dep.dll", "Dep", "1.0.0.0");
        var newer = EmitAssembly("b/Dep.dll", "Dep", "2.0.0.0");
        var oldest = EmitAssembly("c/Dep.dll", "Dep", "0.5.0.0");

        using var context = new UnloadableAssemblyLoadContext();
        context.UseDependencyFiles([older, newer, oldest]);

        var loaded = context.LoadFromAssemblyName(new AssemblyName("Dep"));

        Assert.Equal(newer, loaded.Location);
    }

    [Fact]
    public void DependencyFiles_FallBackToProbingPaths_ForAssembliesTheyDoNotInclude()
    {
        var dep = EmitAssembly("deps/Dep.dll", "Dep", "1.0.0.0");
        var other = EmitAssembly("probe/Other.dll", "Other", "1.0.0.0");
        var notAnAssembly = Path.Combine(_tempDir, "deps", "libnative.so");
        File.WriteAllText(notAnAssembly, "not an assembly");

        using var context = new UnloadableAssemblyLoadContext();
        context.UseProbing([Path.Combine(_tempDir, "probe")]);
        context.UseDependencyFiles([dep, notAnAssembly]);

        Assert.Equal(other, context.LoadFromAssemblyName(new AssemblyName("Other")).Location);
        Assert.Equal(dep, context.LoadFromAssemblyName(new AssemblyName("Dep")).Location);
    }

    [Fact]
    public void DependencyFiles_RespectUseConditions()
    {
        var dep = EmitAssembly("deps/Dep.dll", "Dep", "1.0.0.0");
        FilePath? askedAbout = null;

        using var context = new UnloadableAssemblyLoadContext();
        context.UseProbing([], [(path, _) => { askedAbout = path; return false; }]);
        context.UseDependencyFiles([dep]);

        // Rejected, and the default context does not have it either
        Assert.Throws<FileNotFoundException>(() => context.LoadFromAssemblyName(new AssemblyName("Dep")));
        Assert.Equal(dep, askedAbout?.Path);
    }

    [Theory]
    [InlineData("/x/libe_sqlite3.so", "e_sqlite3", true)]
    [InlineData("/x/libe_sqlite3.so", "libe_sqlite3", true)]
    [InlineData("/x/libe_sqlite3.so", "libe_sqlite3.so", true)]
    [InlineData("/x/libe_sqlite3.dylib", "e_sqlite3", true)]
    [InlineData("/x/e_sqlite3.dll", "e_sqlite3", true)]
    [InlineData("/x/e_sqlite3.dll", "E_SQLITE3.dll", true)]
    [InlineData("/x/libSkiaSharp.so", "libSkiaSharp", true)]
    [InlineData("/x/libe_sqlite3.so", "sqlite3", false)]
    [InlineData("/x/libother.so", "e_sqlite3", false)]
    public void IsNativeLibraryNamed_MatchesHowCodeNamesALibrary(string filePath, string name, bool expected)
    {
        Assert.Equal(expected, UnloadableAssemblyLoadContext.IsNativeLibraryNamed(filePath, name));
    }


    [Fact]
    public void DependencyFiles_LoadAResourceAssemblyForTheCultureThatIsAskedFor()
    {
        // Resource assemblies of different cultures have the same name, and they are not next to the assembly
        // they belong to when that one comes from a package folder
        var german = AssemblyTestHelper.EmitSatelliteAssembly(Path.Combine(_tempDir, "a/de/Dep.resources.dll"), "Dep", "de");
        var french = AssemblyTestHelper.EmitSatelliteAssembly(Path.Combine(_tempDir, "a/fr/Dep.resources.dll"), "Dep", "fr");
        var dep = EmitAssembly("b/Dep.dll", "Dep", "1.0.0.0");

        using var context = new UnloadableAssemblyLoadContext();
        context.UseDependencyFiles([german, french, dep]);

        Assert.Equal(french, context.LoadFromAssemblyName(new AssemblyName("Dep.resources") { CultureName = "fr" }).Location);
        Assert.Equal(german, context.LoadFromAssemblyName(new AssemblyName("Dep.resources") { CultureName = "de" }).Location);
        Assert.Equal(dep, context.LoadFromAssemblyName(new AssemblyName("Dep")).Location);
    }

    [Fact]
    public void DependencyFiles_DoNotStandInForAResourceAssemblyOfAnotherCulture()
    {
        var german = AssemblyTestHelper.EmitSatelliteAssembly(Path.Combine(_tempDir, "de/Dep.resources.dll"), "Dep", "de");

        using var context = new UnloadableAssemblyLoadContext();
        context.UseProbing([Path.Combine(_tempDir, "de")]);
        context.UseDependencyFiles([german]);

        Assert.ThrowsAny<Exception>(
            () => context.LoadFromAssemblyName(new AssemblyName("Dep.resources") { CultureName = "es" }));
    }
}
