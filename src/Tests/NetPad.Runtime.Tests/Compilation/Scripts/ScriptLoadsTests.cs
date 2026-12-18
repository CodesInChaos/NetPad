using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NetPad.CodeAnalysis;
using NetPad.Compilation;
using NetPad.Compilation.CSharp;
using NetPad.Compilation.Scripts;
using NetPad.Compilation.Scripts.Dependencies;
using NetPad.Configuration;
using NetPad.DotNet;
using NetPad.Packages;
using NetPad.DotNet.References;
using NetPad.ExecutionModel.ClientServer;
using NetPad.Scripts;

namespace NetPad.Runtime.Tests.Compilation.Scripts;

public class ScriptLoadsTests : IDisposable
{
    private readonly string _directory;

    public ScriptLoadsTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), "NetPad_Tests", nameof(ScriptLoadsTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, true);
        }
        catch
        {
            // Best effort
        }
    }

    [Fact]
    public void Code_Without_Load_Directives_Loads_Nothing()
    {
        var loads = ScriptLoads.Find("var x = 1;\nConsole.WriteLine(x);", _directory);

        Assert.Same(ScriptLoads.None, loads);
        Assert.Null(loads.Expand("var x = 1;\nConsole.WriteLine(x);"));
    }

    [Fact]
    public void Loaded_Variables_Can_Be_Used_By_The_Script()
    {
        WriteFile("setup.csx", """
                               var context = new System.Text.StringBuilder("hello");
                               var db = context.Length;
                               """);
        var code = """
                   #load "setup.csx"
                   Console.WriteLine(context.ToString() + db);
                   """;

        var expanded = ScriptLoads.Find(code, _directory).Expand(code)!;

        AssertCompiles(expanded.Code);
        Assert.Equal(LineCount(code), LineCount(expanded.Code));
        Assert.Equal([0], expanded.DirectiveLines);
        Assert.Equal(0, expanded.InjectionLine);
        Assert.Equal(0, expanded.InjectionColumn);
    }

    [Fact]
    public void Loaded_Statements_Go_On_One_Line_Without_Comments()
    {
        WriteFile("setup.csx", """
                               // Sets things up
                               var a = 1; // one
                               /* two */ var b =
                                   a + 1;
                               """);
        var code = "#load \"setup.csx\"\nConsole.WriteLine(b);";

        var expanded = ScriptLoads.Find(code, _directory).Expand(code)!;

        Assert.Equal("var a = 1; var b = a + 1;\nConsole.WriteLine(b);", expanded.Code);
    }

    [Fact]
    public void Loaded_Usings_And_References_Are_Collected()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_directory, "bin")).FullName;
        WriteFile("setup.csx", """
                               #r "bin"
                               #r "lib/Some.dll"
                               using System.Text;
                               using static System.Math;
                               using Json = System.Text.Json.JsonSerializer;
                               using unsafe IntPointer = int*;
                               var sb = new StringBuilder();
                               """);
        var code = "#load \"setup.csx\"\nsb.Append(Abs(-1));";

        var loads = ScriptLoads.Find(code, _directory);

        Assert.Equal(
            ["System.Text", "static System.Math", "Json = System.Text.Json.JsonSerializer", "unsafe IntPointer = int*"],
            loads.Usings);
        Assert.Equal(2, loads.References.Count);
        Assert.Equal(folder, Assert.IsType<AssemblyFolderReference>(loads.References[0]).FolderPath);
        Assert.Equal(
            Path.Combine(_directory, "lib", "Some.dll"),
            Assert.IsType<AssemblyFileReference>(loads.References[1]).AssemblyPath);
        AssertCompiles(loads.Expand(code)!.Code, loads.Usings);
    }

    [Fact]
    public void A_Referenced_Folder_That_Is_Not_Built_Yet_Is_Still_A_Folder()
    {
        WriteFile("setup.csx", "#r \"Shop/bin/Debug/net10.0\"\nvar x = 1;");
        var code = "#load \"setup.csx\"\nConsole.WriteLine(x);";

        var loads = ScriptLoads.Find(code, _directory);

        var reference = Assert.Single(loads.References);
        Assert.Equal(
            Path.Combine(_directory, "Shop", "bin", "Debug", "net10.0"),
            Assert.IsType<AssemblyFolderReference>(reference).FolderPath);
    }

    [Fact]
    public void A_Referenced_File_That_Is_There_Is_A_File_Whatever_Its_Name()
    {
        var tool = WriteFile("MyTool", "not really an assembly");
        WriteFile("setup.csx", "#r \"MyTool\"\nvar x = 1;");
        var code = "#load \"setup.csx\"\nConsole.WriteLine(x);";

        var reference = Assert.Single(ScriptLoads.Find(code, _directory).References);

        Assert.Equal(tool, Assert.IsType<AssemblyFileReference>(reference).AssemblyPath);
    }

    [Fact]
    public void A_Folder_Named_Without_A_Path_Is_Found_Once_It_Is_There()
    {
        WriteFile("setup.csx", "#r \"Lib\"\nvar x = 1;");
        var code = "#load \"setup.csx\"\nConsole.WriteLine(x);";
        Assert.Empty(ScriptLoads.Find(code, _directory).Files);

        Directory.CreateDirectory(Path.Combine(_directory, "Lib"));

        // Without the loaded file changing
        var reference = Assert.Single(ScriptLoads.Find(code, _directory).References);
        Assert.Equal(Path.Combine(_directory, "Lib"), Assert.IsType<AssemblyFolderReference>(reference).FolderPath);
    }

    [Fact]
    public void Loads_Have_The_Same_Files_Until_A_File_Changes()
    {
        var setup = WriteFile("setup.csx", "var x = 1;");
        var code = "#load \"setup.csx\"\nConsole.WriteLine(x);";
        var loads = ScriptLoads.Find(code, _directory);

        Assert.True(loads.HasSameFilesAs(ScriptLoads.Find(code, _directory)));
        Assert.False(loads.HasSameFilesAs(null));

        File.WriteAllText(setup, "var x = 12;");
        File.SetLastWriteTimeUtc(setup, DateTime.UtcNow.AddMinutes(1));

        Assert.False(loads.HasSameFilesAs(ScriptLoads.Find(code, _directory)));
    }

    [Fact]
    public void A_Change_Is_To_Loaded_Code_If_It_Touches_The_Loaded_Statements_Or_What_Keeps_Them_Apart()
    {
        WriteFile("setup.csx", "var x = 1;");
        var code = "#load \"setup.csx\"\nusing System.Text;\nConsole.WriteLine(x);";

        var expanded = ScriptLoads.Find(code, _directory).Expand(code)!;
        var usingEnd = "using System.Text;".Length;

        Assert.Equal("\nusing System.Text; var x = 1;\nConsole.WriteLine(x);", expanded.Code);
        Assert.True(expanded.TouchesLoadedCode(0, 0, 0, 0 + 1));
        Assert.True(expanded.TouchesLoadedCode(1, usingEnd, 1, usingEnd + 1));
        Assert.True(expanded.TouchesLoadedCode(1, usingEnd + 3, 1, usingEnd + 3));
        Assert.True(expanded.TouchesLoadedCode(0, 0, 2, 0));
        Assert.False(expanded.TouchesLoadedCode(1, usingEnd, 1, usingEnd));
        Assert.True(expanded.TouchesLoadedCode(1, usingEnd + 1, 1, usingEnd + 1));

        // Where OmniSharp puts a new using directive, and a formatter a line break
        Assert.True(expanded.IsSpaceBeforeLoadedStatements(1, usingEnd, 1, usingEnd + 1));
        Assert.False(expanded.IsSpaceBeforeLoadedStatements(1, usingEnd, 1, usingEnd + 2));
        Assert.False(expanded.IsSpaceBeforeLoadedStatements(0, 0, 0, 1));
        Assert.False(expanded.TouchesLoadedCode(1, 0, 1, 0));
        Assert.False(expanded.TouchesLoadedCode(1, 6, 1, 12));
        Assert.False(expanded.TouchesLoadedCode(2, 0, 2, 7));

        Assert.Equal(6, expanded.ScriptColumnOf(1, 6));
        Assert.Equal(usingEnd, expanded.ScriptColumnOf(1, usingEnd));
        Assert.Equal(usingEnd, expanded.ScriptColumnOf(1, usingEnd + 1));
        Assert.Equal(usingEnd, expanded.ScriptColumnOf(1, usingEnd + 4));
        Assert.Equal(3, expanded.ScriptColumnOf(2, 3));

        // And back, where a position before the loaded statements stays before them
        Assert.Equal(6, expanded.CodeColumnOf(1, 6));
        Assert.Equal(usingEnd, expanded.CodeColumnOf(1, usingEnd));
        Assert.Equal(3, expanded.CodeColumnOf(2, 3));
        Assert.Equal(0, expanded.CodeColumnOf(0, 0));
    }

    [Fact]
    public void Code_After_The_Loaded_Statements_On_A_Using_Line_Keeps_Its_Columns_Both_Ways()
    {
        WriteFile("setup.csx", "var x = 1;");
        var code = "#load \"setup.csx\"\nusing System.Text; Console.WriteLine(x);";

        var expanded = ScriptLoads.Find(code, _directory).Expand(code)!;
        var scriptLine = code.Split('\n')[1];
        var codeLine = expanded.Code.Split('\n')[1];
        var call = scriptLine.IndexOf("Console", StringComparison.Ordinal);

        Assert.Equal("using System.Text; var x = 1; Console.WriteLine(x);", codeLine);
        Assert.Equal(codeLine.IndexOf("Console", StringComparison.Ordinal), expanded.CodeColumnOf(1, call));
        Assert.False(expanded.IsLoadedCode(1, expanded.CodeColumnOf(1, call)));

        for (var column = 0; column <= scriptLine.Length; column++)
        {
            Assert.Equal(column, expanded.ScriptColumnOf(1, expanded.CodeColumnOf(1, column)));
        }
    }

    [Fact]
    public void Statements_Go_After_Usings_That_Follow_The_Directives()
    {
        WriteFile("setup.csx", "var x = 1;");
        var code = "#load \"setup.csx\"\nusing System.Text;\nConsole.WriteLine(new StringBuilder().Append(x));";

        var expanded = ScriptLoads.Find(code, _directory).Expand(code)!;

        Assert.Equal(
            "\nusing System.Text; var x = 1;\nConsole.WriteLine(new StringBuilder().Append(x));",
            expanded.Code);
        Assert.Equal(1, expanded.InjectionLine);
        Assert.Equal("using System.Text; ".Length, expanded.InjectionColumn);
        AssertCompiles(expanded.Code);
    }

    [Fact]
    public void Several_Files_Can_Be_Loaded_And_Each_File_Is_Loaded_Once()
    {
        WriteFile("a.csx", "var a = 1;");
        WriteFile("b.csx", "var b = a + 1;");
        var code = "#load \"a.csx\"\n#load \"b.csx\"\n#load \"./a.csx\"\nConsole.WriteLine(b);";

        var loads = ScriptLoads.Find(code, _directory);
        var expanded = loads.Expand(code)!;

        Assert.Equal(2, loads.Files.Count);
        Assert.Equal("\n\nvar a = 1; var b = a + 1;\nConsole.WriteLine(b);", expanded.Code);
        Assert.Equal([0, 1, 2], expanded.DirectiveLines);
        AssertCompiles(expanded.Code);
    }

    [Fact]
    public void A_Path_Can_Be_Absolute()
    {
        var path = WriteFile("setup.csx", "var x = 1;");
        var code = $"#load \"{path}\"\nConsole.WriteLine(x);";

        var loads = ScriptLoads.Find(code, baseDirectory: null);

        Assert.Equal(path, Assert.Single(loads.Files).FullPath);
    }

    [Fact]
    public void A_Relative_Path_Needs_A_Saved_Script()
    {
        WriteFile("setup.csx", "var x = 1;");
        var code = "#load \"setup.csx\"\nConsole.WriteLine(x);";

        var expanded = ScriptLoads.Find(code, baseDirectory: null).Expand(code)!;

        Assert.StartsWith("#error Could not load \"setup.csx\": a relative path needs the script to be saved", expanded.Code);
    }

    [Fact]
    public void A_Missing_File_Is_An_Error_On_Its_Line()
    {
        var code = "Console.WriteLine(1);";
        code = "// Setup\n#load \"missing.csx\"\n" + code;

        var expanded = ScriptLoads.Find(code, _directory).Expand(code)!;
        var errors = Compile(expanded.Code).Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();

        var error = Assert.Single(errors);
        Assert.Equal(1, error.Location.GetLineSpan().StartLinePosition.Line);
        Assert.Contains("there is no file at", error.GetMessage());
    }

    [Fact]
    public void The_Paths_Of_Files_That_Could_Not_Be_Loaded_Are_Known_Too()
    {
        var setup = WriteFile("setup.csx", "var x = 1;");
        var code = "#load \"setup.csx\"\n#load \"missing.csx\"\nConsole.WriteLine(x);";

        var loads = ScriptLoads.Find(code, _directory);

        Assert.Equal([setup, Path.Combine(_directory, "missing.csx")], loads.Paths);
    }

    [Fact]
    public void A_Directive_In_An_If_Block_Counts_When_The_Script_Is_Compiled_With_The_Symbol()
    {
        WriteFile("setup.csx", "var x = 1;");
        var code = "#if DEBUG\n#load \"setup.csx\"\n#endif\nConsole.WriteLine(x);";

        Assert.Single(ScriptLoads.Find(code, _directory, ["DEBUG"]).Files);
        Assert.Same(ScriptLoads.None, ScriptLoads.Find(code, _directory, ["RELEASE"]));
    }

    [Theory]
    [InlineData(OptimizationLevel.Debug, true)]
    [InlineData(OptimizationLevel.Release, false)]
    public void A_Script_Loads_With_The_Symbols_Of_Its_Optimization_Level(OptimizationLevel level, bool loaded)
    {
        WriteFile("setup.csx", "var x = 1;");
        var script = CreateScript("#if DEBUG\n#load \"setup.csx\"\n#endif\nConsole.WriteLine(1);");
        script.Config.SetOptimizationLevel(level);

        Assert.Equal(loaded, ScriptLoads.Of(script).Files.Count == 1);
    }

    [Fact]
    public void A_Directive_After_Code_Is_An_Error()
    {
        WriteFile("setup.csx", "var x = 1;");
        var code = "Console.WriteLine(1);\n#load \"setup.csx\"";

        var loads = ScriptLoads.Find(code, _directory);
        var expanded = loads.Expand(code)!;

        Assert.Empty(loads.Files);
        Assert.Equal(
            "Console.WriteLine(1);\n#error Could not load \"setup.csx\": #load directives must come before the script's code",
            expanded.Code);
    }

    [Theory]
    [InlineData("#load \"other.csx\"\nvar x = 1;", "a loaded file cannot load other files itself (line 1)")]
    [InlineData("var x = 1;\nclass Foo { }", "a loaded file can only have statements, not declarations of types or namespaces (line 2)")]
    [InlineData("#nullable enable\nvar x = 1;", "#nullable is not supported in a loaded file, only #r is (line 1)")]
    [InlineData("#r \"nuget: Foo, 1.0.0\"\nvar x = 1;", "#r cannot reference a NuGet package, only an assembly or a folder (line 1)")]
    [InlineData("var x = @\"a\nb\";", "a string that spans lines is not supported in a loaded file (line 1)")]
    [InlineData("using @event.Handlers;\nvar x = 1;", "using @event.Handlers is not supported in a loaded file (line 1)")]
    [InlineData("#r \"System.Data\"\nvar x = 1;", "#r \"System.Data\" names no folder or assembly file next to the loaded file; #r takes the path of an assembly or a folder of them, not the name of an assembly (line 1)")]
    public void What_A_Loaded_File_Cannot_Have_Is_An_Error(string content, string error)
    {
        WriteFile("setup.csx", content);
        var code = "#load \"setup.csx\"\nConsole.WriteLine(x);";

        var expanded = ScriptLoads.Find(code, _directory).Expand(code)!;

        Assert.Equal($"#error Could not load \"setup.csx\": {error}\nConsole.WriteLine(x);", expanded.Code);
    }

    [Fact]
    public void Local_Functions_Can_Be_Loaded()
    {
        WriteFile("setup.csx", "int Twice(int x) => x * 2;");
        var code = "#load \"setup.csx\"\nConsole.WriteLine(Twice(2));";

        AssertCompiles(ScriptLoads.Find(code, _directory).Expand(code)!.Code);
    }

    [Fact]
    public void A_Part_Of_The_Script_Without_The_Directives_Gets_The_Loaded_Statements_At_Its_Start()
    {
        WriteFile("setup.csx", "var x = 1;");
        var code = "#load \"setup.csx\"\nConsole.WriteLine(x);";

        var expanded = ScriptLoads.Find(code, _directory).Expand("Console.WriteLine(x);")!;

        Assert.Equal("var x = 1; Console.WriteLine(x);", expanded.Code);
        Assert.Empty(expanded.DirectiveLines);
        Assert.Equal(0, expanded.InjectionLine);
    }

    [Fact]
    public void Only_The_Loaded_Statements_At_The_Start_Of_A_Part_Are_Loaded_Code()
    {
        WriteFile("setup.csx", "var x = 1;");
        var code = "#load \"setup.csx\"\nConsole.WriteLine(x);";

        var expanded = ScriptLoads.Find(code, _directory).Expand("Console.WriteLine(x);")!;

        Assert.True(expanded.IsLoadedCode(0, 0));
        Assert.True(expanded.IsLoadedCode(0, "var x = 1;".Length));
        Assert.False(expanded.IsLoadedCode(0, "var x = 1; ".Length));
        Assert.Equal(0, expanded.ScriptColumnOf(0, "var x = 1; ".Length));
        Assert.Equal(0, expanded.ScriptColumnOf(0, 3));
        Assert.Equal("var x = 1; ".Length, expanded.CodeColumnOf(0, 0));
    }

    [Fact]
    public void A_Part_With_Only_Directives_That_Could_Not_Be_Loaded_Gets_No_Loaded_Statements()
    {
        WriteFile("setup.csx", "var x = 1;");
        var code = "#load \"setup.csx\"\n#load \"missing.csx\"\nConsole.WriteLine(x);";

        var expanded = ScriptLoads.Find(code, _directory).Expand("#load \"missing.csx\"\nConsole.WriteLine(x);")!;

        Assert.StartsWith("#error Could not load \"missing.csx\": there is no file at ", expanded.Code);
        Assert.EndsWith("\nConsole.WriteLine(x);", expanded.Code);
        Assert.Null(expanded.InjectionLine);
    }

    [Fact]
    public void A_Changed_File_Is_Loaded_Again()
    {
        var path = WriteFile("setup.csx", "var x = 1;");
        var code = "#load \"setup.csx\"\nConsole.WriteLine(x);";
        var before = ScriptLoads.Find(code, _directory);

        File.WriteAllText(path, "var x = 22;");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        var after = ScriptLoads.Find(code, _directory);

        Assert.Equal("var x = 1;", Assert.Single(before.Files).Statements);
        Assert.Equal("var x = 22;", Assert.Single(after.Files).Statements);
        Assert.NotEqual(before.Fingerprint, after.Fingerprint);
    }

    [Fact]
    public void Script_Fingerprint_Changes_When_A_Loaded_File_Changes()
    {
        var path = WriteFile("setup.csx", "var x = 1;");
        var script = CreateScript("#load \"setup.csx\"\nConsole.WriteLine(x);");
        var before = script.GetFingerprint().CalculateHash();

        File.WriteAllText(path, "var x = 2;");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));

        Assert.NotEqual(before, script.GetFingerprint().CalculateHash());
    }

    [Fact]
    public void Script_Fingerprint_Without_Loads_Has_No_Loaded_Files_Hash()
    {
        var script = CreateScript("Console.WriteLine(1);");

        Assert.Null(script.GetFingerprint().LoadedFilesHash);
    }

    [Fact]
    public void Parser_Puts_Loaded_Code_And_Usings_In_The_User_Program()
    {
        WriteFile("setup.csx", "using System.Text;\nvar sb = new StringBuilder();");
        var script = CreateScript("#load \"setup.csx\"\nsb.Append(1);");

        var result = new ClientServerCSharpCodeParser().Parse(script);

        Assert.Equal("var sb = new StringBuilder();\nsb.Append(1);", result.UserProgram.Code.Value);
        Assert.Contains("System.Text", result.UserProgram.Usings.Select(u => u.Value));
        Assert.NotNull(result.ExpandedUserCode);
        Assert.True(result.ExpandedUserCode.IsLoadedCode(0, 5));
        Assert.False(result.ExpandedUserCode.IsLoadedCode(1, 0));
    }

    [Fact]
    public void External_Parser_Puts_Loaded_Code_In_The_User_Program()
    {
        WriteFile("setup.csx", "var x = 1;");
        var script = CreateScript("#load \"setup.csx\"\nConsole.WriteLine(x);");

        var result = new NetPad.ExecutionModel.External.ExternalRunnerCSharpCodeParser().Parse(script);

        Assert.Equal("var x = 1;\nConsole.WriteLine(x);", result.UserProgram.Code.Value);
    }

    [Fact]
    public async Task Script_That_Loads_A_File_Compiles()
    {
        WriteFile("setup.csx", "using System.Text;\nvar context = new StringBuilder(\"x\");\nvar db = context.Length;");
        var script = CreateScript("#load \"setup.csx\"\nConsole.WriteLine(db + context.ToString());");

        var result = await ParseAndCompileAsync(script);

        Assert.True(
            result.CompilationResult.Success,
            string.Join("\n", result.CompilationResult.Diagnostics.Select(d => d.ToString())));
    }

    [Fact]
    public async Task Error_In_A_Loaded_File_Is_Reported_On_The_Line_Of_The_Directive()
    {
        WriteFile("setup.csx", "var context = new System.Text.StringBuilder();\nvar db = context.Lenght;");
        var script = CreateScript("// Setup\n#load \"setup.csx\"\nConsole.WriteLine(db);");

        var result = await ParseAndCompileAsync(script);

        var errors = result.CompilationResult.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => DiagnosticsHelper.FormatUserProgramDiagnostic(d, result.ParsingResult))
            .ToArray();
        var error = Assert.Single(errors);
        Assert.StartsWith("(2,1): error CS1061: In a file loaded with #load: ", error);
    }

    [Fact]
    public async Task Error_In_The_Script_After_A_Load_Keeps_Its_Line()
    {
        WriteFile("setup.csx", "var db = 1;");
        var script = CreateScript("#load \"setup.csx\"\n\nConsole.WriteLine(db.Foo);");

        var result = await ParseAndCompileAsync(script);

        var error = Assert.Single(result.CompilationResult.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => DiagnosticsHelper.FormatUserProgramDiagnostic(d, result.ParsingResult)));
        Assert.StartsWith("(3,", error);
        Assert.DoesNotContain("#load", error);
    }

    [Fact]
    public async Task Error_On_The_First_Line_Of_A_Part_Keeps_Its_Line_And_Column()
    {
        WriteFile("setup.csx", "var db = 1;");
        var script = CreateScript("#load \"setup.csx\"\nConsole.WriteLine(db.Foo);");

        var result = await ParseAndCompileAsync(script, "Console.WriteLine(db.Foo);");

        var error = Assert.Single(result.CompilationResult.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => DiagnosticsHelper.FormatUserProgramDiagnostic(d, result.ParsingResult)));
        Assert.StartsWith("(1,22): error CS1061: ", error);
        Assert.DoesNotContain("#load", error);
    }

    [Fact]
    public async Task Script_That_Loads_A_File_In_An_If_Block_Compiles()
    {
        WriteFile("setup.csx", "var db = 1;");
        var script = CreateScript("#if DEBUG\n#load \"setup.csx\"\n#endif\nConsole.WriteLine(db);");

        var result = await ParseAndCompileAsync(script);

        Assert.True(
            result.CompilationResult.Success,
            string.Join("\n", result.CompilationResult.Diagnostics.Select(d => d.ToString())));
    }

    [Fact]
    public async Task Error_In_A_Using_Of_A_Loaded_File_Is_Reported_On_The_Line_Of_The_Directive()
    {
        WriteFile("setup.csx", "using Nowhere.ToBeFound;\nvar db = 1;");
        var script = CreateScript("// Setup\n#load \"setup.csx\"\nConsole.WriteLine(db);");

        var result = await ParseAndCompileAsync(script);

        var error = Assert.Single(result.CompilationResult.Diagnostics
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => DiagnosticsHelper.FormatUserProgramDiagnostic(d, result.ParsingResult)));
        Assert.StartsWith("(2,1): error CS0246: In a file loaded with #load: ", error);
    }

    private static async Task<ParseAndCompileResult> ParseAndCompileAsync(Script script, string? code = null)
    {
        var references = new List<ReferenceDependency>();
        var userVisibleAssemblies = ((IScriptDependencyResolver)new ScriptDependencyResolver(null!, null!))
            .GetUserVisibleAssemblies();

        foreach (var path in userVisibleAssemblies)
        {
            var dependency = new ReferenceDependency(
                new AssemblyFileReference(path),
                Dependant.Shared,
                DependencyLoadStrategy.DeployAndLoad);
            await dependency.LoadAssetsAsync(
                script.Config.TargetFrameworkVersion,
                new Mock<IPackageProvider>().Object,
                CancellationToken.None);
            references.Add(dependency);
        }

        var compiler = new ScriptCompiler(
            new ClientServerCSharpCodeParser(),
            new CSharpCodeCompiler(
                new DotNetInfo(new Settings(), NullLogger<DotNetInfo>.Instance),
                new CodeAnalysisService()));

        return compiler.ParseAndCompile(code ?? script.Code, script, new ScriptDependencies(references, []), CancellationToken.None)!;
    }

    private Script CreateScript(string code)
    {
        var script = ScriptTestHelper.CreateScript(name: "Test Script");
        script.Config.SetNamespaces(ScriptConfigDefaults.DefaultNamespaces);
        script.SetPath(Path.Combine(_directory, "Test Script" + Script.STANDARD_EXTENSION));
        script.UpdateCode(code);
        return script;
    }

    private string WriteFile(string relativePath, string content)
    {
        var path = Path.Combine(_directory, relativePath);
        File.WriteAllText(path, content);
        return path;
    }

    private static int LineCount(string code) => code.Split('\n').Length;

    private static void AssertCompiles(string code, IEnumerable<string>? usings = null)
    {
        var errors = Compile(code, usings).Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(e => e.ToString())) + "\n\n" + code);
    }

    private static IEnumerable<Diagnostic> Compile(string code, IEnumerable<string>? usings = null)
    {
        var header = string.Join("", (usings ?? []).Prepend("System").Select(u => $"global using {u};"));
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Select(p => MetadataReference.CreateFromFile(p));

        var compilation = CSharpCompilation.Create(
            "LoadTest",
            [
                CSharpSyntaxTree.ParseText(code),
                CSharpSyntaxTree.ParseText(header)
            ],
            references,
            // As scripts are compiled
            new CSharpCompilationOptions(OutputKind.ConsoleApplication).WithAllowUnsafe(true));

        return compilation.GetDiagnostics();
    }
}
