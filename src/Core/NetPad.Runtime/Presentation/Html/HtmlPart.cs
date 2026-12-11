namespace NetPad.Presentation.Html;

/// <summary>
/// A part of an output's HTML. Output that takes a while to produce is handed over in parts, see
/// <see cref="HtmlPresenter.SerializeInParts"/>.
/// </summary>
/// <param name="Html">
/// For the first part, the HTML of the whole output, holding the rows read so far. For each part after it,
/// the HTML of the table rows read since the part before.
/// </param>
/// <param name="Index">The position of this part within its output, starting at 0.</param>
/// <param name="IsLast">Whether this is the last part of its output.</param>
/// <param name="ItemCountHtml">
/// The HTML of the item count the output's table should show once this part is added to it. Null for an
/// output that is handed over whole.
/// </param>
public readonly record struct HtmlPart(string Html, int Index, bool IsLast, string? ItemCountHtml);
