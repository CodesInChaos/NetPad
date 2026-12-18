using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using NetPad.CodeAnalysis;
using NetPad.Compilation.Scripts;

namespace NetPad.Compilation;

public static class DiagnosticsHelper
{
    /// <summary>
    /// Writes an error found compiling a script's code as the user should see it: with the line number in the
    /// user's code, and, for an error in a file the script loads with a <c>#load</c> directive, saying so, with the
    /// line of the directive.
    /// </summary>
    public static string FormatUserProgramDiagnostic(Diagnostic diagnostic, CodeParsingResult parsingResult)
    {
        if (parsingResult.ExpandedUserCode is not { } expanded
            || !diagnostic.Location.IsInSource
            || diagnostic.Id == ExpandedScriptCode.FailedLoadDiagnosticId)
        {
            return ReduceStacktraceLineNumbers(diagnostic, parsingResult.UserProgramStartLineNumber);
        }

        var position = diagnostic.Location.GetLineSpan().StartLinePosition;
        var line = position.Line + 1 - parsingResult.UserProgramStartLineNumber;

        string Format(int reportedLine, int column, string message) =>
            $"({reportedLine},{column}): {diagnostic.Severity.ToString().ToLowerInvariant()} {diagnostic.Id}: {message}";

        // The usings come before the user's code, those of the loaded files among them
        if (line < 1
            && diagnostic.Location.SourceTree?.GetRoot().FindNode(diagnostic.Location.SourceSpan)
                .FirstAncestorOrSelf<UsingDirectiveSyntax>() is { } usingDirective
            && expanded.LineOfLoadedUsing(usingDirective.GetNamespaceString()) is { } usingLine)
        {
            return Format(usingLine + 1, 1, ExpandedScriptCode.InLoadedFile(diagnostic.GetMessage()));
        }

        if (expanded.IsLoadedCode(line - 1, position.Character))
        {
            return Format(line, 1, ExpandedScriptCode.InLoadedFile(diagnostic.GetMessage()));
        }

        return Format(line, expanded.ScriptColumnOf(line - 1, position.Character) + 1, diagnostic.GetMessage());
    }

    /// <summary>
    /// Changes the line number of the diagnostic message by subtracting the specified value from the line number.
    /// </summary>
    public static string ReduceStacktraceLineNumbers(Diagnostic diagnostic, int subtract)
    {
        var err = diagnostic.ToString();

        if (!err.StartsWith('('))
        {
            return err;
        }

        var errParts = err.Split(':');
        var span = errParts.First().Trim(['(', ')']);
        var spanParts = span.Split(',');
        var lineNumberStr = spanParts[0];

        return int.TryParse(lineNumberStr, out int lineNumber)
            ? $"({lineNumber - subtract},{spanParts[1]}):{errParts.Skip(1).JoinToString(":")}"
            : err;
    }
}
