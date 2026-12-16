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
    // The opening tag of a container, the way DumpContainerHtmlConverter writes it.
    private static readonly Regex _openingTagRegex = new(
        $"<div class=\"{DumpContainerHtmlConverter.CssClass}\" {DumpContainerHtmlConverter.IdAttribute}=\"(?<id>[^\"]*)\" "
        + $"{DumpContainerHtmlConverter.VersionAttribute}=\"(?<version>\\d+)\"(?: style=\"[^\"]*\")?>",
        RegexOptions.Compiled);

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
        StringBuilder? result = null;

        // Up to where html has been copied to the result, and from where it is searched for the next container
        var copied = 0;
        var searchFrom = 0;

        while (_openingTagRegex.Match(html, searchFrom) is { Success: true } tag)
        {
            // If this container is left as it is, the containers in its content are next.
            var contentStart = searchFrom = tag.Index + tag.Length;
            var id = tag.Groups["id"].Value;
            var shownVersion = long.Parse(tag.Groups["version"].Value);

            // The container already shows the other updates, or later ones.
            var missed = updates[id]
                .Where(u => u.ContainerUpdate!.Version > shownVersion)
                .ToArray();

            if (missed.Length == 0 || !TryFindContentEnd(html, contentStart, id, out var contentEnd))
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

            result ??= new StringBuilder(html.Length);
            result.Append(html, copied, tag.Index - copied);
            result.Append($"<div class=\"{DumpContainerHtmlConverter.CssClass}\" ");
            result.Append($"{DumpContainerHtmlConverter.IdAttribute}=\"{last.ContainerId}\" ");
            result.Append($"{DumpContainerHtmlConverter.VersionAttribute}=\"{last.Version}\"");

            if (!string.IsNullOrWhiteSpace(last.Style))
            {
                result.Append($" style=\"{DumpContainerHtmlConverter.EscapeAttributeValue(last.Style)}\"");
            }

            // The content of a container, and so of an update, can show containers that have updates too.
            // A container that shows itself was written after the update it is in was made, so it
            // already shows that update's version and is not updated again.
            result.Append('>').Append(Apply(content.ToString(), updates));

            copied = searchFrom = contentEnd;
        }

        return result == null
            ? html
            : result.Append(html, copied, html.Length - copied).ToString();
    }

    /// <summary>
    /// Finds where the content of a container's element ends, given where it starts: at the end marker of
    /// that container which is not the one of the same container shown inside it.
    /// </summary>
    private static bool TryFindContentEnd(string html, int contentStart, string containerId, out int contentEnd)
    {
        var endMarker = DumpContainerHtmlConverter.EndMarker(containerId);
        var idAttribute = $"{DumpContainerHtmlConverter.IdAttribute}=\"{containerId}\"";
        var searchFrom = contentStart;
        var depth = 1;

        while (true)
        {
            contentEnd = html.IndexOf(endMarker, searchFrom, StringComparison.Ordinal);

            if (contentEnd < 0)
            {
                return false;
            }

            // A container can show itself, in which case its element is in its own content.
            var nested = html.IndexOf(idAttribute, searchFrom, contentEnd - searchFrom, StringComparison.Ordinal);

            if (nested >= 0)
            {
                depth++;
                searchFrom = nested + idAttribute.Length;
            }
            else if (--depth == 0)
            {
                return true;
            }
            else
            {
                searchFrom = contentEnd + endMarker.Length;
            }
        }
    }
}
