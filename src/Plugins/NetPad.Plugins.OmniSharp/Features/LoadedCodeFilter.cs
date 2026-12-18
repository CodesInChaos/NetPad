using System.Diagnostics.CodeAnalysis;
using NetPad.Compilation.Scripts;
using ModifiedFileResponse = NetPad.Plugins.OmniSharp.Features.Common.FileOperation.ModifiedFileResponse;
using OmniSharp.Models;
using OmniSharp.Models.Diagnostics;

namespace NetPad.Plugins.OmniSharp.Features;

/// <summary>
/// Keeps what OmniSharp says about code that a script loads with <c>#load</c> directives out of the editor, or
/// moves it to where the editor can show it. OmniSharp has the script's code with the statements of the loaded
/// files put in on the lines of the directives (see <see cref="NetPad.Compilation.Scripts.ScriptLoads"/>), while
/// the editor has the directives there. Lines and columns here count from 1, as OmniSharp's do, and are positions
/// in OmniSharp's code unless a method says they are the editor's.
/// </summary>
internal static class LoadedCodeFilter
{
    /// <summary>
    /// Whether a position is in code that the editor does not have, which OmniSharp has for <c>#load</c> directives.
    /// There is nothing to tell the editor about such a position: the editor has a <c>#load</c> directive there.
    /// </summary>
    public static bool IsLoadedCode(this AppOmniSharpServer server, int line, int column) =>
        server.LoadedCode?.IsLoadedCode(line - 1, column - 1) == true;

    /// <summary>
    /// Whether a range has any of the code that the editor does not have, which OmniSharp has for <c>#load</c>
    /// directives.
    /// </summary>
    public static bool TouchesLoadedCode(
        this AppOmniSharpServer server,
        int startLine,
        int startColumn,
        int endLine,
        int endColumn) =>
        server.LoadedCode?.TouchesLoadedCode(startLine - 1, startColumn - 1, endLine - 1, endColumn - 1) == true;

    /// <summary>
    /// The column OmniSharp has for a position in the editor's code. Only one after the loaded statements, on the
    /// line of the script's using directives that they were put on, has another one.
    /// </summary>
    public static int OmniSharpColumnOf(this AppOmniSharpServer server, int line, int column) =>
        server.LoadedCode is { } loadedCode ? loadedCode.CodeColumnOf(line - 1, column - 1) + 1 : column;

    /// <summary>
    /// The column the editor has for a position in OmniSharp's code: see <see cref="OmniSharpColumnOf"/>.
    /// </summary>
    public static int EditorColumnOf(this AppOmniSharpServer server, int line, int column) =>
        server.LoadedCode is { } loadedCode ? loadedCode.ScriptColumnOf(line - 1, column - 1) + 1 : column;

    /// <summary>
    /// Moves the position of a request from the editor to where it is in OmniSharp's code.
    /// </summary>
    public static void MoveToOmniSharp(this AppOmniSharpServer server, Request request) =>
        request.Column = server.OmniSharpColumnOf(request.Line, request.Column);

    /// <summary>
    /// Moves the position of a request from the editor to where it is in OmniSharp's code, and says whether it is
    /// in code OmniSharp has that the editor does not (see <see cref="IsLoadedCode"/>), which has nothing to tell
    /// the editor about.
    /// </summary>
    /// <returns>False if the position is in code the editor does not have.</returns>
    public static bool TryMoveToOmniSharp(this AppOmniSharpServer server, Request request)
    {
        server.MoveToOmniSharp(request);
        return !server.IsLoadedCode(request.Line, request.Column);
    }

    /// <summary>
    /// A range of the editor's code, as a range of OmniSharp's code.
    /// </summary>
    [return: NotNullIfNotNull(nameof(range))]
    public static OmniSharpRange? ToOmniSharp(this AppOmniSharpServer server, OmniSharpRange? range) =>
        range == null
            ? null
            : new OmniSharpRange
            {
                Start = server.ToOmniSharp(range.Start),
                End = server.ToOmniSharp(range.End)
            };

    private static OmniSharpPoint ToOmniSharp(this AppOmniSharpServer server, OmniSharpPoint point) =>
        new() { Line = point.Line, Column = server.OmniSharpColumnOf(point.Line, point.Column) };

    /// <summary>
    /// A range of OmniSharp's code, as a range of the editor's code.
    /// </summary>
    public static OmniSharpRange ToEditor(this AppOmniSharpServer server, OmniSharpRange range) =>
        new()
        {
            Start = server.ToEditor(range.Start),
            End = server.ToEditor(range.End)
        };

    /// <summary>
    /// A position in OmniSharp's code, as a position in the editor's code.
    /// </summary>
    public static OmniSharpPoint ToEditor(this AppOmniSharpServer server, OmniSharpPoint point) =>
        new() { Line = point.Line, Column = server.EditorColumnOf(point.Line, point.Column) };

    /// <summary>
    /// Moves a place OmniSharp found in its code to where it is in the editor's code.
    /// </summary>
    private static void MoveToEditor(this AppOmniSharpServer server, QuickFix quickFix)
    {
        quickFix.Column = server.EditorColumnOf(quickFix.Line, quickFix.Column);
        quickFix.EndColumn = server.EditorColumnOf(quickFix.EndLine, quickFix.EndColumn);
    }

    /// <summary>
    /// Moves the text a completion item puts in to where it goes in the editor's code, and leaves out the other
    /// changes it makes that would change code the editor does not have.
    /// </summary>
    public static void MoveToEditor(this AppOmniSharpServer server, OmniSharpCompletionItem item)
    {
        if (server.LoadedCode == null)
        {
            return;
        }

        if (item.TextEdit != null)
        {
            item.TextEdit = server.WithoutLoadedCode([item.TextEdit]).FirstOrDefault();
        }

        if (item.AdditionalTextEdits != null)
        {
            item.AdditionalTextEdits = server.WithoutLoadedCode(item.AdditionalTextEdits);
        }
    }

    /// <summary>
    /// Moves a completion item the editor has, as <see cref="MoveToEditor(AppOmniSharpServer, OmniSharpCompletionItem)"/>
    /// made it, back to where it is in OmniSharp's code, for a request about it.
    /// </summary>
    public static void MoveToOmniSharp(this AppOmniSharpServer server, OmniSharpCompletionItem item)
    {
        if (server.LoadedCode == null)
        {
            return;
        }

        foreach (var change in (item.AdditionalTextEdits ?? []).Append(item.TextEdit).OfType<LinePositionSpanTextChange>())
        {
            change.StartColumn = server.OmniSharpColumnOf(change.StartLine, change.StartColumn);
            change.EndColumn = server.OmniSharpColumnOf(change.EndLine, change.EndColumn);
        }
    }

    /// <summary>
    /// Moves the changes to files, such as those of a rename, to where they go in the editor's code, unless any of
    /// them would change code the editor does not have: then none of them can be made in the editor.
    /// </summary>
    /// <returns>False, and the changes as they were, if any would change code the editor does not have.</returns>
    public static bool TryMoveToEditor(this AppOmniSharpServer server, IEnumerable<ModifiedFileResponse> files)
    {
        var loadedCode = server.LoadedCode;
        if (loadedCode == null)
        {
            return true;
        }

        // Only the script's code has code put in for #load directives
        var modifiedFiles = files.Where(file => server.IsScriptFile(file.FileName)).ToArray();
        if (modifiedFiles.Any(file => file.Changes?.Any(c => TouchesLoadedCode(loadedCode, c)) == true))
        {
            return false;
        }

        foreach (var file in modifiedFiles)
        {
            file.Changes = loadedCode.WithoutLoadedCode(file.Changes);
        }

        return true;
    }

    private static bool TouchesLoadedCode(ExpandedScriptCode loadedCode, LinePositionSpanTextChange change) =>
        !IsNewUsingAfterUsingLine(loadedCode, change)
        && loadedCode.TouchesLoadedCode(
            change.StartLine - 1,
            change.StartColumn - 1,
            change.EndLine - 1,
            change.EndColumn - 1);

    /// <summary>
    /// Whether a change adds a using directive after the script's last one, which the loaded statements were put
    /// after: OmniSharp makes it in place of the space that keeps them apart, which is the end of the line in the
    /// editor. A formatter's line break there is not one.
    /// </summary>
    private static bool IsNewUsingAfterUsingLine(ExpandedScriptCode loadedCode, LinePositionSpanTextChange change) =>
        loadedCode.IsSpaceBeforeLoadedStatements(
            change.StartLine - 1,
            change.StartColumn - 1,
            change.EndLine - 1,
            change.EndColumn - 1)
        && change.NewText?.TrimStart().StartsWith("using ", StringComparison.Ordinal) == true;

    /// <summary>
    /// Leaves out the text changes that would change code the editor does not have, and moves the others to where
    /// they go in the editor's code.
    /// </summary>
    [return: NotNullIfNotNull(nameof(changes))]
    public static LinePositionSpanTextChange[]? WithoutLoadedCode(
        this AppOmniSharpServer server,
        IEnumerable<LinePositionSpanTextChange>? changes) =>
        server.LoadedCode.WithoutLoadedCode(changes);

    /// <summary>
    /// Leaves out the text changes to code with loads put in that would change what was put in, and moves the
    /// others to where they go in the code without them: for changes to code other than what OmniSharp has, such as
    /// that of a request to format the editor's code.
    /// </summary>
    /// <param name="loadedCode">The code the changes are to. Null when nothing was put in.</param>
    /// <param name="changes">The changes.</param>
    [return: NotNullIfNotNull(nameof(changes))]
    public static LinePositionSpanTextChange[]? WithoutLoadedCode(
        this ExpandedScriptCode? loadedCode,
        IEnumerable<LinePositionSpanTextChange>? changes)
    {
        if (changes == null || loadedCode == null)
        {
            return changes as LinePositionSpanTextChange[] ?? changes?.ToArray();
        }

        var result = changes.Where(c => !TouchesLoadedCode(loadedCode, c)).ToArray();

        foreach (var change in result)
        {
            if (IsNewUsingAfterUsingLine(loadedCode, change))
            {
                // Inserted at the end of the line, as the editor takes a new using directive: from its start
                change.NewText = change.NewText.TrimStart();
            }

            change.StartColumn = loadedCode.ScriptColumnOf(change.StartLine - 1, change.StartColumn - 1) + 1;
            change.EndColumn = loadedCode.ScriptColumnOf(change.EndLine - 1, change.EndColumn - 1) + 1;
        }

        return result;
    }

    /// <summary>
    /// Moves the errors that OmniSharp finds in code that a script loads to the whole line they are on in the
    /// editor, which is the line of a <c>#load</c> directive or of a <c>using</c> directive just after them. Leaves
    /// out anything less than an error there: a loaded file declares variables a script may not use, say.
    /// </summary>
    public static TQuickFix[] WithLoadedCodeErrorsOnTheirLine<TQuickFix>(
        this AppOmniSharpServer server,
        IEnumerable<TQuickFix> quickFixes) where TQuickFix : QuickFix
    {
        if (server.LoadedCode == null)
        {
            return quickFixes as TQuickFix[] ?? quickFixes.ToArray();
        }

        var result = new List<TQuickFix>();

        foreach (var quickFix in quickFixes)
        {
            if (!server.IsScriptFile(quickFix.FileName))
            {
                result.Add(quickFix);
                continue;
            }

            if (!server.IsLoadedCode(quickFix.Line, quickFix.Column))
            {
                server.MoveToEditor(quickFix);
                result.Add(quickFix);
                continue;
            }

            if (quickFix is DiagnosticLocation diagnostic
                && !string.Equals(diagnostic.LogLevel, "Error", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            MoveToTheirLine(quickFix, server.ScriptCode);

            if (quickFix is not DiagnosticLocation { Id: ExpandedScriptCode.FailedLoadDiagnosticId })
            {
                quickFix.Text = ExpandedScriptCode.InLoadedFile(quickFix.Text);
            }

            result.Add(quickFix);
        }

        return result.ToArray();
    }

    /// <summary>
    /// Moves the places OmniSharp finds in code that a script loads, such as the declaration of a variable a loaded
    /// file declares, to the whole line they are on in the editor: that of the <c>#load</c> directive, as a rule.
    /// </summary>
    public static QuickFix[] WithLoadedCodeOnItsLine(this AppOmniSharpServer server, IEnumerable<QuickFix> quickFixes)
    {
        if (server.LoadedCode == null)
        {
            return quickFixes as QuickFix[] ?? quickFixes.ToArray();
        }

        var scriptCode = server.ScriptCode;

        return quickFixes
            .Select(quickFix =>
            {
                if (!server.IsScriptFile(quickFix.FileName))
                {
                    return quickFix;
                }

                if (server.IsLoadedCode(quickFix.Line, quickFix.Column))
                {
                    // For a usage, the text is that of its line
                    quickFix.Text = MoveToTheirLine(quickFix, scriptCode).Trim();
                }
                else
                {
                    server.MoveToEditor(quickFix);
                }

                return quickFix;
            })
            // A line can have several, of a loaded file's statements
            .DistinctBy(quickFix => (quickFix.Line, quickFix.Column, quickFix.EndLine, quickFix.EndColumn))
            .ToArray();
    }

    /// <summary>
    /// Whether a file OmniSharp names is the one with the script's code, which is the only one with code put in for
    /// <c>#load</c> directives. A place without a file is in the file a request was about, which is that one.
    /// </summary>
    private static bool IsScriptFile(this AppOmniSharpServer server, string? fileName) =>
        fileName == null || fileName == server.Project.UserProgramFilePath;

    /// <summary>
    /// Makes a place span the whole of its line of the script's code, and gets the text of that line.
    /// </summary>
    private static string MoveToTheirLine(QuickFix quickFix, string scriptCode)
    {
        var lineText = LineOf(scriptCode, quickFix.Line);

        quickFix.Column = 1;
        quickFix.EndLine = quickFix.Line;
        quickFix.EndColumn = lineText.Length + 1;

        return lineText;
    }

    /// <summary>
    /// The text of a line of code, counted from 1, without its line break. Empty past the end of the code.
    /// </summary>
    private static string LineOf(string code, int line)
    {
        var start = 0;
        for (var i = 1; i < line; i++)
        {
            var lineBreak = code.IndexOf('\n', start);
            if (lineBreak < 0)
            {
                return string.Empty;
            }

            start = lineBreak + 1;
        }

        var end = code.IndexOf('\n', start);
        return code[start..(end < 0 ? code.Length : end)].TrimEnd('\r');
    }
}
