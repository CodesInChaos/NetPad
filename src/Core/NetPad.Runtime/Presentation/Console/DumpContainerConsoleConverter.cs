using Dumpy.Console;
using Dumpy.Console.Converters;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace NetPad.Presentation.Console;

/// <summary>
/// Writes a <see cref="DumpContainer"/> that is part of another object as what it contains. Console
/// output cannot change once it is written, so there is nothing else of the container to represent.
/// </summary>
internal class DumpContainerConsoleConverter : ConsoleConverter<DumpContainer>
{
    public override bool CanConvert(Type typeToConvert) => typeof(DumpContainer).IsAssignableFrom(typeToConvert);

    public override IRenderable Convert(DumpContainer? value, Type targetType, ConsoleDumpOptions options)
    {
        IRenderable content = Text.Empty;

        value?.WriteContent(
            items =>
            {
                var renderables = items
                    .Select(item => ConsoleDumper.DumpToRenderable(item, item.GetType(), options))
                    .ToArray();

                content = renderables.Length == 1 ? renderables[0] : new Rows(renderables);
            },
            updatesFollow: false);

        return content;
    }
}
