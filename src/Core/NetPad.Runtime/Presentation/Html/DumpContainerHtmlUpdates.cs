using System.Text;
using System.Text.RegularExpressions;

namespace NetPad.Presentation.Html;

/// <summary>
/// Applies the updates of dump containers to HTML that <see cref="DumpContainerHtmlConverter"/> already
/// wrote. This is for a consumer that reads output once and has no rendered output to apply an update
/// to, so it gets what each container ended up showing in place of the updates.
/// </summary>
internal static class DumpContainerHtmlUpdates
{
    private const string IdAttributeStart = DumpContainerHtmlConverter.IdAttribute + "=\"";

    private static readonly Regex _versionAttributeRegex =
        new(DumpContainerHtmlConverter.VersionAttribute + "=\"(\\d+)\"", RegexOptions.Compiled);

    private static readonly Regex _divTagRegex = new(@"<div(?=[\s>])|</div>", RegexOptions.Compiled);

    /// <summary>
    /// Returns the outputs without the container updates among them, each showing its containers the way
    /// those updates left them. An update for a container that no output shows is left out.
    /// </summary>
    public static List<ScriptOutput> Fold(IReadOnlyList<ScriptOutput> outputs)
    {
        // Each container's updates in the order of their versions, which is the order they apply in.
        var updates = outputs
            .Where(o => o.ContainerUpdate != null)
            .OrderBy(o => o.ContainerUpdate!.Version)
            .ToLookup(o => o.ContainerUpdate!.ContainerId);

        if (updates.Count == 0)
        {
            return [..outputs];
        }

        return outputs
            .Where(o => o.ContainerUpdate == null)
            .Select(o => o.Format == ScriptOutputFormat.Html && !string.IsNullOrEmpty(o.Body)
                ? o with { Body = Apply(o.Body, updates) }
                : o)
            .ToList();
    }

    /// <summary>
    /// Applies to every container element in <paramref name="html"/> the updates it does not show yet.
    /// </summary>
    private static string Apply(string html, ILookup<string, ScriptOutput> updates)
    {
        var searchFrom = 0;

        while (true)
        {
            var idAttributeIndex = html.IndexOf(IdAttributeStart, searchFrom, StringComparison.Ordinal);
            var idIndex = idAttributeIndex + IdAttributeStart.Length;
            var idEnd = idAttributeIndex < 0 ? -1 : html.IndexOf('"', idIndex);

            if (idEnd < 0)
            {
                return html;
            }

            // What comes after the opening tag is searched as well, also when it was just put there: the
            // content of a container, and so of an update, can show containers that have updates too.
            // A container that shows itself was written after the update it is in was made, so it
            // already shows that update's version and is not updated again.
            searchFrom = idEnd;

            var containerUpdates = updates[html[idIndex..idEnd]];

            if (!containerUpdates.Any() || !TryFindOpeningTag(html, idAttributeIndex, out var start, out var contentStart))
            {
                continue;
            }

            var openingTag = html[start..contentStart];
            var versionMatch = _versionAttributeRegex.Match(openingTag);
            var shownVersion = versionMatch.Success ? long.Parse(versionMatch.Groups[1].Value) : 0;

            // The container already shows the other updates, or later ones.
            var missed = containerUpdates.Where(u => u.ContainerUpdate!.Version > shownVersion).ToArray();

            if (missed.Length == 0 || !TryFindContentEnd(html, contentStart, out var contentEnd))
            {
                continue;
            }

            var content = new StringBuilder().Append(html, contentStart, contentEnd - contentStart);

            foreach (var update in missed)
            {
                if (update.ContainerUpdate!.Mode == DumpContainerUpdateMode.Replace)
                {
                    content.Clear();
                }

                if (update.ContainerUpdate.Mode != DumpContainerUpdateMode.Style)
                {
                    content.Append(update.Body);
                }
            }

            // Every update carries the version and the style its container has after it.
            var last = missed[^1].ContainerUpdate!;

            openingTag = SetAttribute(openingTag, DumpContainerHtmlConverter.VersionAttribute, last.Version.ToString());
            openingTag = SetAttribute(
                openingTag,
                "style",
                string.IsNullOrWhiteSpace(last.Style) ? null : DumpContainerHtmlConverter.EscapeAttributeValue(last.Style));

            html = string.Concat(html.AsSpan(0, start), openingTag, content.ToString(), html.AsSpan(contentEnd));
            searchFrom = start + openingTag.Length;
        }
    }

    /// <summary>
    /// Finds the opening tag that has the attribute at <paramref name="attributeIndex"/>: where it starts,
    /// and where the content of its element starts, which is right after it.
    /// </summary>
    private static bool TryFindOpeningTag(string html, int attributeIndex, out int start, out int contentStart)
    {
        contentStart = -1;
        start = html.LastIndexOf('<', attributeIndex);

        if (start < 0 || string.CompareOrdinal(html, start, "<div", 0, 4) != 0)
        {
            return false;
        }

        // The opening tag ends at the first '>' that is not part of an attribute value.
        var inAttributeValue = false;

        for (var i = attributeIndex; i < html.Length; i++)
        {
            if (html[i] == '"')
            {
                inAttributeValue = !inAttributeValue;
            }
            else if (html[i] == '>' && !inAttributeValue)
            {
                contentStart = i + 1;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Finds where the content of the element that starts its content at <paramref name="contentStart"/>
    /// ends: right before the closing tag that is not the one of an element inside it.
    /// </summary>
    private static bool TryFindContentEnd(string html, int contentStart, out int contentEnd)
    {
        var depth = 1;

        for (var tag = _divTagRegex.Match(html, contentStart); tag.Success; tag = tag.NextMatch())
        {
            depth += tag.Value[1] == '/' ? -1 : 1;

            if (depth == 0)
            {
                contentEnd = tag.Index;
                return true;
            }
        }

        contentEnd = -1;
        return false;
    }

    private static string SetAttribute(string openingTag, string name, string? value)
    {
        var withoutAttribute = Regex.Replace(openingTag, $" {Regex.Escape(name)}=\"[^\"]*\"", string.Empty);

        return value == null
            ? withoutAttribute
            : $"{withoutAttribute[..^1]} {name}=\"{value}\">";
    }
}
