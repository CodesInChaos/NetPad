using NetPad.Media;
using O2Html;
using O2Html.Common;
using O2Html.Dom;

namespace NetPad.Presentation.Html;

/// <summary>
/// Prepares output for presentation by formatting it as HTML.
/// </summary>
public static class HtmlPresenter
{
    private static readonly HtmlSerializerOptions _htmlSerializerOptions;

    static HtmlPresenter()
    {
        _htmlSerializerOptions = new()
        {
            ReferenceLoopHandling = ReferenceLoopHandling.IgnoreAndSerializeCyclicReference,
            DoNotSerializeNonRootEmptyCollections = true,
            Converters =
            {
                new ImageHtmlConverter(),
                new AudioHtmlConverter(),
                new VideoHtmlConverter(),
                new MediaFileHtmlConverter(),
                new MediaFileCollectionConverter(),
                new DumpContainerHtmlConverter(),
                new DumpContainerCollectionHtmlConverter()
            },
        };

        var configFileValues = PresentationSettings.GetConfigFileValues();

        UpdateSerializerSettings(configFileValues.maxDepth, configFileValues.maxCollectionSerializeLength);
    }

    public static bool IsDotNetTypeWithStringRepresentation(Type type) => HtmlSerializer.IsDotNetTypeWithStringRepresentation(type);

    public static void UpdateSerializerSettings(uint? maxDepth, uint? maxCollectionSerializeLength)
    {
        _htmlSerializerOptions.MaxDepth = maxDepth ?? PresentationSettings.MaxDepth;
        _htmlSerializerOptions.MaxCollectionSerializeLength = maxCollectionSerializeLength ?? PresentationSettings.MaxCollectionLength;
    }

    /// <summary>
    /// Serializes output to an HTML <see cref="Element"/>.
    /// </summary>
    /// <param name="output">The object to serialize.</param>
    /// <param name="options">Dump options</param>
    /// <param name="isError">
    /// If true, output will be considered an error. This has no effect if <paramref name="output"/> is
    /// an <see cref="Exception"/> as exceptions are always considered errors.
    /// </param>
    /// <returns>An HTML <see cref="Element"/> representing the <paramref name="output"/>.</returns>
    public static Element SerializeToElement(
        object? output,
        DumpOptions? options = null,
        bool isError = false)
    {
        return SerializeToElement(output, options, isError, serialize: null);
    }

    /// <summary>
    /// Serializes output to an HTML <see cref="Element"/>, using <paramref name="serialize"/> to convert
    /// the output itself. This is how a converter serializes output it contains as part of a larger
    /// serialization, so the depth and the objects already serialized are carried over. Null serializes
    /// the output on its own.
    /// </summary>
    internal static Element SerializeToElement(
        object? output,
        DumpOptions? options,
        bool isError,
        Func<Node>? serialize)
    {
        options ??= new DumpOptions();

        Node node;

        try
        {
            node = SerializeToNode(output, options, serialize: serialize);
        }
        catch (Exception ex)
        {
            return WrapFailure(ex, output, options);
        }

        return WrapInGroup(node, output, options, isError);
    }

    /// <summary>
    /// Serializes output to HTML and hands it to <paramref name="onPart"/>.
    /// <para>
    /// Most output is handed over whole. Output that is a collection which takes longer than
    /// <paramref name="partInterval"/> to read is handed over in parts instead, so that the rows read so
    /// far can be shown while the rest are still being read. The first part is then the HTML of the whole
    /// output holding the rows read so far, and each part after it holds the rows read since.
    /// </para>
    /// </summary>
    /// <param name="output">The object to serialize.</param>
    /// <param name="options">Dump options</param>
    /// <param name="partInterval">How long to gather rows for before handing them over as a part.</param>
    /// <param name="onPart">
    /// Receives the HTML of the output, and what part of the output it is; null if it is the whole output.
    /// Parts are handed over in order and one at a time. Parts other than the last are handed over from
    /// another thread, while the calling thread waits for the collection's next item. The last part, or
    /// the whole output, is handed over on the calling thread before this method returns.
    /// </param>
    /// <returns>
    /// Null, unless reading the collection failed after its first part was handed over. The output then
    /// ends with the rows read up to the failure, and the HTML of the failure is returned. It is an output
    /// of its own, to be shown after the one that was cut short.
    /// </returns>
    public static string? SerializeInParts(
        object? output,
        DumpOptions? options,
        TimeSpan partInterval,
        Action<string, ScriptOutputPart?> onPart)
    {
        ArgumentNullException.ThrowIfNull(onPart);

        if (partInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(partInterval), "Must be greater than zero.");
        }

        return new HtmlPartSerializer(output, options ?? new DumpOptions(), partInterval, onPart).Serialize();
    }

    /// <summary>
    /// Serializes output to an HTML node, before it is wrapped in a group.
    /// </summary>
    /// <param name="output">The object to serialize.</param>
    /// <param name="options">Dump options</param>
    /// <param name="rootCollectionStarted">
    /// Called if <paramref name="output"/> is a collection, before its first item is read.
    /// </param>
    /// <param name="serialize">
    /// Converts the output itself, in place of a serializer of its own. See
    /// <see cref="SerializeToElement(object?, DumpOptions?, bool, Func{Node}?)"/>.
    /// </param>
    internal static Node SerializeToNode(
        object? output,
        DumpOptions options,
        Action<CollectionProgress>? rootCollectionStarted = null,
        Func<Node>? serialize = null)
    {
        // If output is already an HTML DOM element, do not serialize it.
        if (output is Node node)
        {
            return node;
        }

        if (options.CodeType != null && output is string code)
        {
            return TextNode.RawText(code);
        }

        if (serialize != null)
        {
            return serialize();
        }

        var serializer = HtmlSerializer.Create(_htmlSerializerOptions);
        serializer.RootCollectionStarted = rootCollectionStarted;

        return serializer.Serialize(output, output?.GetType() ?? typeof(object));
    }

    /// <summary>
    /// Presents the failure to serialize output, in place of that output.
    /// </summary>
    internal static Element WrapFailure(Exception failure, object? output, DumpOptions options)
    {
        var node = HtmlSerializer.Serialize("Could not serialize object to HTML. " + failure, _htmlSerializerOptions);

        return WrapInGroup(node, output, options, isError: true);
    }

    /// <summary>
    /// Wraps serialized output in the group element that all output is presented in.
    /// </summary>
    internal static Element WrapInGroup(Node node, object? output, DumpOptions options, bool isError)
    {
        if (output is Exception)
        {
            isError = true;
        }

        bool isTitled = options.Title != null;

        // ALL outputs are wrapped in a <div class="group"></div>
        var group = new Element("div").AddClass("group");

        bool outputIsOnlyEscapedText = ContainsOnlyEscapedText(node);

        if (options.CssClasses?.Length > 0)
        {
            group.AddClass(options.CssClasses);
        }

        if (isError)
        {
            group.AddClass("error");
        }

        if (isTitled)
        {
            group.AddClass("titled")
                .AddAndGetElement("h6")
                .AddClass("title")
                .AddEscapedText(options.Title);

            if (outputIsOnlyEscapedText)
            {
                node = new Element("span").AddClass("text").AddChild(node);
            }
        }

        node = HandleSourceCode(node, group, options);

        group.AddChild(node);

        if (outputIsOnlyEscapedText)
        {
            group.AddClass("text");

            if (options.AppendNewLineToAllTextOutput == true)
            {
                group.AddElement("<br/>");
            }
        }
        else if (output is Image)
        {
            group.AddClass("image");
        }
        else if (output is Audio)
        {
            group.AddClass("audio");
        }
        else if (output is Video)
        {
            group.AddClass("video");
        }

        if (options.DestructAfterMs > 0)
        {
            group.SetAttribute("data-destruct", options.DestructAfterMs.Value.ToString());
        }

        return group;
    }

    /// <summary>
    /// Serializes output to an HTML string.
    /// </summary>
    /// <param name="output">The object to serialize.</param>
    /// <param name="options">Dump options</param>
    /// <param name="isError">
    /// If true, output will be considered an error. This has no effect if <paramref name="output"/> is
    /// an <see cref="Exception"/> as</param> as exceptions are always considered errors.
    /// <returns>An HTML string representation of <paramref name="output"/>.</returns>
    public static string Serialize(
        object? output,
        DumpOptions? options = null,
        bool isError = false
    )
    {
        return SerializeToElement(output, options, isError).ToHtml();
    }

    /// <summary>
    /// Serializes the content of a <see cref="DumpContainerUpdate"/> to the HTML that goes inside the
    /// container's element.
    /// </summary>
    public static string SerializeContainerContent(IReadOnlyList<object> items)
    {
        return string.Concat(items.Select(item => Serialize(item)));
    }

    internal static bool ContainsOnlyEscapedText(Node node)
    {
        return node is TextNode { IsEscaped: true } ||
               (node is Element element &&
                element.Children.Any() &&
                element.Children.All(c => c is TextNode { IsEscaped: true }));
    }

    internal static Node HandleSourceCode(Node serializedOutput, Element group, DumpOptions options)
    {
        bool outputIsCodeString = options.CodeType != null && serializedOutput is TextNode { IsEscaped: false };
        Element? codeElement = GetPreCodeElement(serializedOutput);

        bool shouldBeRenderedAsCode = outputIsCodeString || codeElement != null;

        if (!shouldBeRenderedAsCode)
        {
            return serializedOutput;
        }

        group.AddClass("code");

        if (codeElement == null)
        {
            var textNode = (TextNode)serializedOutput;

            var pre = new Element("pre");

            codeElement = pre.AddAndGetElement("code")
                .AddText(
                    // Angle brackets in code elements need to be escaped for proper rendering.
                    textNode.Text?
                        .Replace("<", HtmlConsts.HtmlLessThan)
                        .Replace(">", HtmlConsts.HtmlGreaterThan) ?? string.Empty
                );

            serializedOutput = pre;
        }

        if (options.CodeType != null)
        {
            codeElement.SetAttribute("language", options.CodeType);
        }

        return serializedOutput;
    }

    private static Element? GetPreCodeElement(Node node)
    {
        if (node is not Element { TagName: "pre" } element)
        {
            return null;
        }

        var codeElements = element.ChildElements.Where(el => el.TagName == "code").ToArray();

        if (codeElements.Length != 1)
        {
            return null;
        }

        return codeElements.First();
    }
}
