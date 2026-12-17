using System;

namespace O2Html.Dom.Elements;

/// <summary>
/// Shown in place of a value that could not be replaced, see <see cref="HtmlSerializerOptions.ValueReplacement"/>.
/// </summary>
public class ValueReplacementFailed : Element
{
    public ValueReplacementFailed(Type type, Exception failure, string cssClass) : base("span")
    {
        this.AddEscapedText(GetMessage(type, failure));
        this.AddClass(cssClass);
    }

    /// <summary>
    /// The text shown in place of a value of a type that could not be replaced.
    /// </summary>
    public static string GetMessage(Type type, Exception failure)
    {
        return $"Could not get what to show for {type.GetReadableName()}. {failure.GetType().Name}: {failure.Message}";
    }
}
