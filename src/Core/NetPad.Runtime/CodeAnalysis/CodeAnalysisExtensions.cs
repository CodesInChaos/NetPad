using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace NetPad.CodeAnalysis;

public static class CodeAnalysisExtensions
{
    /// <summary>
    /// Gets the namespace value specified by the using directive: what comes after the <c>using</c> keyword, with
    /// the <c>static</c> and <c>unsafe</c> keywords it has.
    /// </summary>
    public static string GetNamespaceString(this UsingDirectiveSyntax node)
    {
        var keywords = new[] { node.StaticKeyword, node.UnsafeKeyword }
            .Where(k => !k.IsKind(SyntaxKind.None))
            .Select(k => k.Text);

        return string.Join(' ',
            keywords.Concat(node.ChildNodes()
                .Select(x => x.NormalizeWhitespace().ToFullString())));
    }
}
