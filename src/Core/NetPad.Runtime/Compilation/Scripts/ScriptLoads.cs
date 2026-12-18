using System.Collections.Concurrent;
using System.IO;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using NetPad.CodeAnalysis;
using NetPad.DotNet;
using NetPad.DotNet.CodeAnalysis;
using NetPad.DotNet.References;
using NetPad.Scripts;

namespace NetPad.Compilation.Scripts;

/// <summary>
/// The files a script brings in with <c>#load "path"</c> directives. The directives go at the top of the script,
/// before its code (<c>using</c> directives may come before or after them). A loaded file is C#: it can reference
/// assemblies with <c>#r "path"</c> (an assembly file or a folder of them), import namespaces with <c>using</c>
/// directives, and have statements, such as declarations of variables that the script then uses.
/// </summary>
/// <remarks>
/// A loaded file's statements become part of the script, as if they were written in the script ahead of its own
/// statements. They are put on a line of their own of the script's (see <see cref="Expand"/>), so that the script's
/// own code keeps its line numbers, in the editor as well as in errors.
/// </remarks>
public sealed class ScriptLoads
{
    private const string LoadKeyword = "#load";

    private static readonly CSharpParseOptions _scriptParseOptions =
        new(LanguageVersion.Latest, kind: SourceCodeKind.Script);

    private static readonly CSharpParseOptions _regularParseOptions = new(LanguageVersion.Latest);

    private static readonly ConcurrentDictionary<string, CachedFile> _fileCache = new();

    private readonly IReadOnlyList<string> _preprocessorSymbols;
    private readonly Dictionary<string, LoadResult> _resultsByPathText;

    // The statements of the loaded files, on one line
    private readonly string _statements;

    private ScriptLoads(
        IReadOnlyList<string> preprocessorSymbols,
        Dictionary<string, LoadResult> resultsByPathText,
        IReadOnlyList<LoadedFile> files)
    {
        _preprocessorSymbols = preprocessorSymbols;
        _resultsByPathText = resultsByPathText;
        _statements = string.Join(" ", files.Select(f => f.Statements).Where(s => s.Length > 0));
        Files = files;
        Paths = resultsByPathText.Values.Select(r => r.FullPath).OfType<string>().Distinct().ToArray();
        Usings = files.SelectMany(f => f.Usings).Distinct(StringComparer.Ordinal).ToArray();
        References = files.SelectMany(f => f.References).Distinct().ToArray();
    }

    /// <summary>
    /// Loads of a script that has no <c>#load</c> directives.
    /// </summary>
    public static ScriptLoads None { get; } = new([], [], []);

    /// <summary>
    /// The files that were loaded, in the order the script loads them, each once.
    /// </summary>
    public IReadOnlyList<LoadedFile> Files { get; }

    /// <summary>
    /// The full paths of the files the <c>#load</c> directives name, whether they could be loaded or not: what
    /// is there to watch for changes that change what the script loads.
    /// </summary>
    public IReadOnlyList<string> Paths { get; }

    /// <summary>
    /// The namespaces the loaded files import, for the script to import too.
    /// </summary>
    public IReadOnlyList<string> Usings { get; }

    /// <summary>
    /// The assemblies, and folders of them, that the loaded files reference, for the script to reference too.
    /// </summary>
    public IReadOnlyList<Reference> References { get; }

    /// <summary>
    /// Text that changes whenever what the loaded files bring to the script changes. Empty when nothing is loaded.
    /// </summary>
    public string Fingerprint => string.Join("\n", Files.Select(f => f.Fingerprint));

    /// <summary>
    /// Finds the <c>#load</c> directives in a script's code, and loads the files they name.
    /// </summary>
    public static ScriptLoads Of(Script script) => script.Config.Kind == ScriptKind.SQL
        // SQL has no #load directives
        ? None
        : Find(
            script.Code,
            script.DirectoryPath,
            PreprocessorSymbols.For(script.Config.OptimizationLevel, script.Config.TargetFrameworkVersion));

    /// <summary>
    /// Everything a script references: its own references, and those of the files it loads.
    /// </summary>
    /// <param name="script">The script.</param>
    /// <param name="loads">The script's loads, if they were found already.</param>
    public static IReadOnlyList<Reference> ReferencesOf(Script script, ScriptLoads? loads = null) =>
        script.Config.References.Concat((loads ?? Of(script)).References).Distinct().ToArray();

    /// <summary>
    /// Puts what a script loads with <c>#load</c> directives into code of the script (see <see cref="Expand"/>).
    /// Null when the script loads nothing, or is of a kind that cannot load files, such as SQL.
    /// </summary>
    /// <param name="script">The script.</param>
    /// <param name="code">The script's code, or a part of it.</param>
    public static ExpandedScriptCode? ExpandScript(Script script, string code) => Of(script).Expand(code);

    /// <summary>
    /// Whether other loads have the very same files as these, as they were when these were loaded. Not when a
    /// file was changed in between, even if what it has is the same again.
    /// </summary>
    /// <param name="other">The other loads. Null for none.</param>
    public bool HasSameFilesAs(ScriptLoads? other) =>
        Files.SequenceEqual(other?.Files ?? [], ReferenceEqualityComparer.Instance);

    /// <summary>
    /// Finds the <c>#load</c> directives in code, and loads the files they name.
    /// </summary>
    /// <param name="code">The code of a script.</param>
    /// <param name="baseDirectory">
    /// The directory that relative paths in the directives are relative to: the directory the script is saved in.
    /// Null for a script that is not saved, which can only load files by their full path.
    /// </param>
    /// <param name="preprocessorSymbols">
    /// The preprocessor symbols the script is compiled with, which say which <c>#load</c> directives in
    /// <c>#if</c> blocks count.
    /// </param>
    public static ScriptLoads Find(string code, string? baseDirectory, IReadOnlyList<string>? preprocessorSymbols = null)
    {
        preprocessorSymbols ??= [];
        var analysis = Analysis.Of(code, preprocessorSymbols);
        if (analysis.Directives.Count == 0)
        {
            return None;
        }

        var results = new Dictionary<string, LoadResult>(StringComparer.Ordinal);
        var files = new List<LoadedFile>();

        foreach (var directive in analysis.Directives)
        {
            if (directive.Misplaced || results.ContainsKey(directive.PathText))
            {
                continue;
            }

            var result = Load(directive.PathText, baseDirectory);
            results.Add(directive.PathText, result);

            if (result.File != null && files.All(f => f.FullPath != result.File.FullPath))
            {
                files.Add(result.File);
            }
        }

        return new ScriptLoads(preprocessorSymbols, results, files);
    }

    /// <summary>
    /// Turns code of the script into code that compiles: each <c>#load</c> directive is blanked out, and the
    /// statements of the loaded files are put after the last <c>#load</c> or <c>using</c> directive at the top
    /// of the code, on the same line, so that no line of the code moves. A directive that could not be loaded
    /// becomes an <c>#error</c> directive that says why, so that the error is reported on its line.
    /// </summary>
    /// <param name="code">
    /// The code of the script these loads were found in, or a part of it, such as a selection the user runs.
    /// A part with no <c>#load</c> directives of its own gets the statements of the script's loaded files at
    /// its start.
    /// </param>
    /// <returns>The code with the loads put in. Null when nothing is loaded, and the code is as it is.</returns>
    public ExpandedScriptCode? Expand(string code)
    {
        if (ReferenceEquals(this, None))
        {
            return null;
        }

        var analysis = Analysis.Of(code, _preprocessorSymbols);
        var text = SourceText.From(code);
        var changes = new List<TextChange>();
        var directiveLines = new List<int>();
        var usingLines = new Dictionary<string, int>(StringComparer.Ordinal);

        Directive? lastLoaded = null;

        foreach (var directive in analysis.Directives)
        {
            var line = text.Lines.GetLineFromPosition(directive.Position);
            directiveLines.Add(line.LineNumber);

            var result = directive.Misplaced ? null : _resultsByPathText.GetValueOrDefault(directive.PathText);
            var error = directive.Misplaced ? "#load directives must come before the script's code"
                // A directive this script did not have when its loads were found
                : result == null ? "the script changed while it was being loaded; try again"
                : result.Error;

            if (error != null)
            {
                changes.Add(new TextChange(line.Span, $"#error Could not load \"{directive.PathText}\": {error}"));
            }
            else
            {
                changes.Add(new TextChange(line.Span, string.Empty));
                lastLoaded = directive;

                foreach (var loadedUsing in result!.File?.Usings ?? [])
                {
                    usingLines.TryAdd(loadedUsing, line.LineNumber);
                }
            }
        }

        int? injectionLine = null;
        int injectionColumn = 0;

        if (_statements.Length > 0)
        {
            if (analysis.LastUsingEnd is { } usingEnd
                && (lastLoaded == null || usingEnd > lastLoaded.Position))
            {
                // After the using directives, which have to come before any statement
                changes.Add(new TextChange(new TextSpan(usingEnd, 0), " " + _statements));
                var line = text.Lines.GetLineFromPosition(usingEnd);
                injectionLine = line.LineNumber;
                injectionColumn = usingEnd - line.Start + 1;
            }
            else if (lastLoaded != null)
            {
                var line = text.Lines.GetLineFromPosition(lastLoaded.Position);
                var index = changes.FindIndex(c => c.Span == line.Span);
                changes[index] = new TextChange(line.Span, _statements);
                injectionLine = line.LineNumber;
            }
            else if (analysis.Directives.Count == 0)
            {
                // A part of the script without the directives
                changes.Add(new TextChange(new TextSpan(0, 0), _statements + " "));
                injectionLine = 0;
            }

            // Otherwise the code has directives, and none of them could be loaded: their errors say why, and the
            // statements cannot go on the line of an #error directive
        }

        var expanded = changes.Count == 0 ? code : text.WithChanges(changes).ToString();

        return new ExpandedScriptCode(
            expanded,
            this,
            directiveLines,
            injectionLine,
            injectionColumn,
            injectionLine == null ? injectionColumn : injectionColumn + _statements.Length)
        {
            LoadedUsingLines = usingLines
        };
    }

    /// <summary>
    /// A quick check that rules out most code that has no <c>#load</c> directive, without parsing it.
    /// </summary>
    private static bool MayHaveDirectives(string? code) =>
        code != null && code.Contains(LoadKeyword, StringComparison.Ordinal);

    private static LoadResult Load(string pathText, string? baseDirectory)
    {
        if (string.IsNullOrWhiteSpace(pathText))
        {
            return new LoadResult(null, null, "#load needs the path of a file in quotes");
        }

        var fullPath = ResolvePath(pathText, baseDirectory);
        if (fullPath == null)
        {
            return new LoadResult(null, null, "a relative path needs the script to be saved first; use a full path");
        }

        FileInfo fileInfo;
        try
        {
            fileInfo = new FileInfo(fullPath);
            if (!fileInfo.Exists)
            {
                return new LoadResult(fullPath, null, $"there is no file at {fullPath}");
            }
        }
        catch (Exception ex)
        {
            return new LoadResult(fullPath, null, ex.Message);
        }

        var stamp = (fileInfo.LastWriteTimeUtc, fileInfo.Length);

        if (_fileCache.TryGetValue(fullPath, out var cached) && cached.Stamp == stamp)
        {
            return cached.Result;
        }

        LoadResult result;
        try
        {
            result = new LoadResult(fullPath, LoadedFile.Parse(fullPath, File.ReadAllText(fullPath)), null);
        }
        catch (LoadException ex)
        {
            result = new LoadResult(fullPath, null, ex.Message);

            if (ex.DependsOnFileSystem)
            {
                // It is not only the file that decides it, so it is looked at again the next time
                return result;
            }
        }
        catch (IOException ex)
        {
            return new LoadResult(fullPath, null, ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            return new LoadResult(fullPath, null, ex.Message);
        }

        _fileCache[fullPath] = new CachedFile(stamp, result);
        return result;
    }

    /// <summary>
    /// Gets the full path of a path that is either absolute, starts with <c>~/</c> for the user's home
    /// directory, or is relative to <paramref name="baseDirectory"/>. Null when it is relative and there is no
    /// directory it can be relative to.
    /// </summary>
    internal static string? ResolvePath(string path, string? baseDirectory)
    {
        if (path == "~" || path.StartsWith("~/", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            path = Path.Combine(home, path.Length > 2 ? path[2..] : string.Empty);
        }

        if (Path.IsPathRooted(path))
        {
            return Path.GetFullPath(path);
        }

        return baseDirectory == null ? null : Path.GetFullPath(Path.Combine(baseDirectory, path));
    }

    /// <summary>
    /// The directives in code, found without walking the parts of it that have none.
    /// </summary>
    private static IEnumerable<DirectiveTriviaSyntax> DirectivesOf(CompilationUnitSyntax root)
    {
        for (var directive = root.GetFirstDirective(); directive != null; directive = directive.GetNextDirective())
        {
            yield return directive;
        }
    }

    private sealed record LoadResult(string? FullPath, LoadedFile? File, string? Error);

    private sealed record CachedFile((DateTime LastWriteTimeUtc, long Length) Stamp, LoadResult Result);

    private sealed record Directive(int Position, string PathText, bool Misplaced);

    /// <summary>
    /// Where the <c>#load</c> directives are in code, and where its <c>using</c> directives end.
    /// </summary>
    private sealed record Analysis(IReadOnlyList<Directive> Directives, int? LastUsingEnd)
    {
        // The code analyzed last: a script's code is looked at several times for each change and each run.
        // A class, so that it is read and written in one piece.
        private static Memo? _last;

        public static Analysis Empty { get; } = new([], null);

        public static Analysis Of(string code, IReadOnlyList<string> preprocessorSymbols)
        {
            if (!MayHaveDirectives(code))
            {
                return Empty;
            }

            if (_last is { } last && last.Code == code && last.PreprocessorSymbols.SequenceEqual(preprocessorSymbols))
            {
                return last.Analysis;
            }

            var analysis = Analyze(code, preprocessorSymbols);
            _last = new Memo(code, preprocessorSymbols, analysis);
            return analysis;
        }

        private sealed record Memo(string Code, IReadOnlyList<string> PreprocessorSymbols, Analysis Analysis);

        private static Analysis Analyze(string code, IReadOnlyList<string> preprocessorSymbols)
        {
            // With the symbols the script is compiled with, so that a directive counts if and only if the
            // compiler sees it
            var parseOptions = _regularParseOptions.WithPreprocessorSymbols(preprocessorSymbols);
            var root = (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(code, parseOptions).GetRoot();

            // Where the script's own code starts, which the directives have to come before
            var codeStart = ((SyntaxNode?)root.AttributeLists.FirstOrDefault() ?? root.Members.FirstOrDefault())
                ?.SpanStart ?? root.EndOfFileToken.SpanStart;

            var directives = DirectivesOf(root)
                .OfType<LoadDirectiveTriviaSyntax>()
                .Where(d => d.IsActive)
                .Select(d => new Directive(
                    d.SpanStart,
                    d.File.IsMissing ? string.Empty : d.File.ValueText,
                    d.SpanStart > codeStart))
                .ToArray();

            int? lastUsingEnd = root.Usings.LastOrDefault() is { } lastUsing && lastUsing.Span.End <= codeStart
                ? lastUsing.Span.End
                : null;

            return new Analysis(directives, lastUsingEnd);
        }
    }

    private sealed class LoadException(string message) : Exception(message)
    {
        /// <summary>
        /// Whether the error is about what is or is not on disk, besides the loaded file, which can change without
        /// the file changing.
        /// </summary>
        public bool DependsOnFileSystem { get; init; }
    }

    /// <summary>
    /// A file a script loads, taken apart into what the script gets from it.
    /// </summary>
    public sealed class LoadedFile
    {
        private LoadedFile(string fullPath, string statements, string[] usings, Reference[] references)
        {
            FullPath = fullPath;
            Statements = statements;
            Usings = usings;
            References = references;
            // What the file references is in the script's references, which the script's fingerprint covers
            Fingerprint = string.Join("\n", usings.Prepend(statements).Prepend(fullPath));
        }

        /// <summary>
        /// The full path of the file.
        /// </summary>
        public string FullPath { get; }

        /// <summary>
        /// The statements in the file, on one line.
        /// </summary>
        public string Statements { get; }

        /// <summary>
        /// The namespaces the file imports, in the form <see cref="NetPad.DotNet.CodeAnalysis.Using"/> takes.
        /// </summary>
        public IReadOnlyList<string> Usings { get; }

        /// <summary>
        /// The assemblies, and folders of them, that the file references with <c>#r</c>.
        /// </summary>
        public IReadOnlyList<Reference> References { get; }

        internal string Fingerprint { get; }

        internal static LoadedFile Parse(string fullPath, string content)
        {
            var root = (CompilationUnitSyntax)CSharpSyntaxTree
                .ParseText(content, _scriptParseOptions, fullPath)
                .GetRoot();

            var directory = Path.GetDirectoryName(fullPath);
            var references = new List<Reference>();

            foreach (var directive in DirectivesOf(root))
            {
                switch (directive)
                {
                    case ReferenceDirectiveTriviaSyntax reference:
                        references.Add(GetReference(reference, directory));
                        break;
                    case LoadDirectiveTriviaSyntax:
                        throw new LoadException(
                            $"a loaded file cannot load other files itself (line {LineOf(directive)})");
                    case ShebangDirectiveTriviaSyntax:
                        break;
                    default:
                        throw new LoadException(
                            $"#{directive.DirectiveNameToken.Text} is not supported in a loaded file, only #r is " +
                            $"(line {LineOf(directive)})");
                }
            }

            if (root.Externs.Count > 0)
            {
                throw new LoadException($"extern alias is not supported in a loaded file (line {LineOf(root.Externs[0])})");
            }

            if (root.AttributeLists.Count > 0)
            {
                throw new LoadException(
                    $"attributes are not supported in a loaded file (line {LineOf(root.AttributeLists[0])})");
            }

            var usings = root.Usings.Select(GetUsing).ToArray();

            foreach (var member in root.Members)
            {
                // At the top of a script, a variable declaration is a field and a function is a method. As
                // statements of the script that loads the file, they are a local variable and a local function.
                if (member is not (GlobalStatementSyntax or FieldDeclarationSyntax or MethodDeclarationSyntax
                    or IncompleteMemberSyntax))
                {
                    throw new LoadException(
                        "a loaded file can only have statements, not declarations of types or namespaces " +
                        $"(line {LineOf(member)})");
                }
            }

            return new LoadedFile(fullPath, JoinOnOneLine(root.Members), usings, references.Distinct().ToArray());
        }

        private static Reference GetReference(ReferenceDirectiveTriviaSyntax directive, string? directory)
        {
            var pathText = directive.File.IsMissing ? string.Empty : directive.File.ValueText;

            if (string.IsNullOrWhiteSpace(pathText))
            {
                throw new LoadException($"#r needs the path of an assembly in quotes (line {LineOf(directive)})");
            }

            if (pathText.StartsWith("nuget:", StringComparison.OrdinalIgnoreCase))
            {
                throw new LoadException(
                    $"#r cannot reference a NuGet package, only an assembly or a folder (line {LineOf(directive)})");
            }

            var path = ResolvePath(pathText, directory)!;

            // Told apart by the name more than by what is there, which can change without the loaded file
            // changing: a project's output folder is not there until the project is built. A file that is there is
            // a file, whatever its name.
            if (IsAssemblyFileName(path) || File.Exists(path))
            {
                return new AssemblyFileReference(path);
            }

            // A folder that is not there, named without a path, is more likely the name of an assembly, as other
            // tools take with #r
            if (pathText.IndexOfAny(['/', '\\']) < 0 && !Directory.Exists(path))
            {
                throw new LoadException(
                    $"#r \"{pathText}\" names no folder or assembly file next to the loaded file; #r takes the " +
                    $"path of an assembly or a folder of them, not the name of an assembly (line {LineOf(directive)})")
                {
                    DependsOnFileSystem = true
                };
            }

            return new AssemblyFolderReference(path);
        }

        private static bool IsAssemblyFileName(string path)
        {
            var extension = Path.GetExtension(path);
            return extension.Equals(".dll", StringComparison.OrdinalIgnoreCase)
                   || extension.Equals(".exe", StringComparison.OrdinalIgnoreCase);
        }

        private static string GetUsing(UsingDirectiveSyntax directive)
        {
            var value = directive.GetNamespaceString();

            try
            {
                // What the script's usings can have
                _ = new Using(value);
            }
            catch (ArgumentException)
            {
                throw new LoadException(
                    $"using {value} is not supported in a loaded file (line {LineOf(directive)})");
            }

            return value;
        }

        /// <summary>
        /// Writes code on one line with the same tokens, with a space where there was whitespace, a comment or a
        /// line break between two of them.
        /// </summary>
        private static string JoinOnOneLine(IEnumerable<SyntaxNode> nodes)
        {
            var builder = new StringBuilder();
            SyntaxToken? previous = null;

            foreach (var token in nodes.SelectMany(n => n.DescendantTokens()))
            {
                if (token.Text.Contains('\n') || token.Text.Contains('\r'))
                {
                    throw new LoadException(
                        $"a string that spans lines is not supported in a loaded file (line {LineOf(token)})");
                }

                if (previous is { } p && (p.HasTrailingTrivia || token.HasLeadingTrivia) && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(token.Text);
                previous = token;
            }

            return builder.ToString();
        }

        private static int LineOf(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

        private static int LineOf(SyntaxToken token) =>
            token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
    }
}

/// <summary>
/// Code of a script with the code of the files it loads put in, as <see cref="ScriptLoads.Expand"/> makes it.
/// </summary>
/// <param name="Code">The code, with the same lines as the script's code.</param>
/// <param name="Loads">The loads that were put in.</param>
/// <param name="DirectiveLines">The lines, counted from 0, that held <c>#load</c> directives.</param>
/// <param name="InjectionLine">
/// The line, counted from 0, that the loaded statements were put on. Null if there were none.
/// </param>
/// <param name="InjectionColumn">The column, counted from 0, that the loaded statements start at.</param>
/// <param name="InjectionEndColumn">The column, counted from 0, just after the loaded statements.</param>
public sealed record ExpandedScriptCode(
    string Code,
    ScriptLoads Loads,
    IReadOnlyList<int> DirectiveLines,
    int? InjectionLine,
    int InjectionColumn,
    int InjectionEndColumn)
{
    /// <summary>
    /// The id of the error that a <c>#load</c> directive that could not be loaded is reported as: it becomes an
    /// <c>#error</c> directive, which says why itself.
    /// </summary>
    public const string FailedLoadDiagnosticId = "CS1029";

    /// <summary>
    /// The message for a compiler error in the code of a loaded file, which is reported on a line of the script.
    /// </summary>
    public static string InLoadedFile(string message) => $"In a file loaded with #load: {message}";

    /// <summary>
    /// For each using directive of the loaded files, the line, counted from 0, of the first <c>#load</c> directive
    /// that brings it.
    /// </summary>
    public IReadOnlyDictionary<string, int> LoadedUsingLines { get; init; } = new Dictionary<string, int>();

    /// <summary>
    /// The line, counted from 0, to report something about a using directive of the loaded files on: that of the
    /// <c>#load</c> directive that brings it, or that of the loaded statements, in code without the directives.
    /// Null if no loaded file has the using directive.
    /// </summary>
    /// <param name="value">
    /// The using directive, as <see cref="CodeAnalysisExtensions.GetNamespaceString"/> writes it.
    /// </param>
    public int? LineOfLoadedUsing(string value) =>
        LoadedUsingLines.TryGetValue(value, out var line) ? line
        : Loads.Usings.Contains(value) ? InjectionLine ?? DirectiveLines.FirstOrDefault()
        : null;

    /// <summary>
    /// Whether a position in <see cref="Code"/> is in what was put in for the <c>#load</c> directives: on the line
    /// of a directive, or in the loaded statements. Text the script has there is not what <see cref="Code"/> has.
    /// </summary>
    /// <param name="line">The line, counted from 0.</param>
    /// <param name="column">The column, counted from 0.</param>
    public bool IsLoadedCode(int line, int column) =>
        DirectiveLines.Contains(line)
        || (line == InjectionLine && column >= InjectionColumn && column <= InjectionEndColumn);

    /// <summary>
    /// Whether a range of <see cref="Code"/>, such as that of a change to make to it, has any of what was put in for
    /// the <c>#load</c> directives (see <see cref="IsLoadedCode"/>). Lines and columns count from 0; the end is
    /// just after the range.
    /// </summary>
    public bool TouchesLoadedCode(int startLine, int startColumn, int endLine, int endColumn)
    {
        var isInsertion = startLine == endLine && startColumn == endColumn;

        // Inserting at the start of a line, such as a using directive at the top, changes nothing on it
        if (isInsertion && startColumn == 0)
        {
            return false;
        }

        if (DirectiveLines.Any(l => l >= startLine && l <= endLine))
        {
            return true;
        }

        if (InjectionLine is not { } line || line < startLine || line > endLine)
        {
            return false;
        }

        var from = line == startLine ? startColumn : 0;
        var to = line == endLine ? endColumn : int.MaxValue;

        return isInsertion
            // Inserting at the end of the script's line is not inserting into the loaded statements
            ? from > InsertedAt && from <= InjectionEndColumn
            : from <= InjectionEndColumn && to > InsertedAt;
    }

    /// <summary>
    /// Whether a range of <see cref="Code"/> is just the space that keeps the loaded statements apart from a
    /// <c>using</c> directive they were put after, which is where the script's line ends. Lines and columns count
    /// from 0; the end is just after the range.
    /// </summary>
    public bool IsSpaceBeforeLoadedStatements(int startLine, int startColumn, int endLine, int endColumn) =>
        startLine == InjectionLine
        && endLine == InjectionLine
        && !DirectiveLines.Contains(startLine)
        && IsAfterUsing
        && startColumn == InsertedAt
        && endColumn == InjectionColumn;

    /// <summary>
    /// The column in the script's code of a position in <see cref="Code"/>. Only positions on the line the loaded
    /// statements were put on, when it is a line of the script's code and not of a <c>#load</c> directive, have
    /// another column: one in the loaded statements is where they were put in, and one after them, in code of the
    /// script's, is moved back by their length.
    /// </summary>
    /// <param name="line">The line, counted from 0.</param>
    /// <param name="column">The column, counted from 0.</param>
    public int ScriptColumnOf(int line, int column)
    {
        if (line != InjectionLine || DirectiveLines.Contains(line) || column < InjectionColumn)
        {
            return column;
        }

        return column > InjectionEndColumn
            ? column - InsertedLength
            // After a using directive, the end of its line; at the start of a line, its start
            : InsertedAt;
    }

    /// <summary>
    /// The column in <see cref="Code"/> of a position in the script's code: what <see cref="ScriptColumnOf"/> gives
    /// back the other way. A position where the loaded statements were put in stays before them, at the end of the
    /// script's using directive, unless they were put at the start of the line.
    /// </summary>
    /// <param name="line">The line, counted from 0.</param>
    /// <param name="column">The column, counted from 0.</param>
    public int CodeColumnOf(int line, int column)
    {
        if (line != InjectionLine || DirectiveLines.Contains(line))
        {
            return column;
        }

        return column < InsertedAt || (column == InsertedAt && IsAfterUsing)
            ? column
            : column + InsertedLength;
    }

    // Whether the loaded statements were put after a using directive, with a space before them, rather than at the
    // start of a line, with one after them
    private bool IsAfterUsing => InjectionColumn > 0;

    // The column of the script's code that the loaded statements and their space were put in at
    private int InsertedAt => IsAfterUsing ? InjectionColumn - 1 : 0;

    // The length of the loaded statements and their space
    private int InsertedLength => InjectionEndColumn - InjectionColumn + 1;
}
