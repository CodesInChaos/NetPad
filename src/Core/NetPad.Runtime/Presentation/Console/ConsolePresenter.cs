using Dumpy;
using Dumpy.Console;
using Spectre.Console;

namespace NetPad.Presentation.Console;

/// <summary>
/// Presents output to user. Optimized for outputting to a Console. In contrast to other Presenters in this library
/// this Presenter handles the process of presentation of the output by printing it directly to the Console.
/// </summary>
public static class ConsolePresenter
{
    private static readonly int _maxDepth;

    // One for each combination of plainText and minimal, see GetOptions.
    private static readonly CachedOptions?[] _options = new CachedOptions?[4];

    static ConsolePresenter()
    {
        var configFileValues = PresentationSettings.GetConfigFileValues();
        var configuredMaxDepth = configFileValues.maxDepth ?? PresentationSettings.MaxDepth;

        // Deep object graphs are unwieldy on the console
        _maxDepth = configuredMaxDepth > 10 ? 10 : (int)configuredMaxDepth;
    }

    /// <summary>
    /// The options to dump with. Options remember the converter they found for a type, so they are made anew when
    /// the dump rules change, for a rule to apply to a type that was dumped before it was registered.
    /// </summary>
    private static ConsoleDumpOptions GetOptions(bool plainText, bool minimal)
    {
        var rulesVersion = DumpRules.Version;
        var index = (plainText ? 2 : 0) + (minimal ? 1 : 0);
        var cached = Volatile.Read(ref _options[index]);

        if (cached == null || cached.RulesVersion != rulesVersion)
        {
            cached = new CachedOptions(rulesVersion, CreateOptions(plainText, minimal));
            Volatile.Write(ref _options[index], cached);
        }

        return cached.Options;

        static ConsoleDumpOptions CreateOptions(bool plainText, bool minimal)
        {
            // Only asked for converters, which are then used with the options below.
            var withoutRules = new ConsoleDumpOptions { Converters = { new DumpContainerConsoleConverter() } };

            var options = new ConsoleDumpOptions
            {
                ReferenceLoopHandling = ReferenceLoopHandling.IgnoreAndSerializeCyclicReference,
                MaxDepth = _maxDepth,
                Converters =
                {
                    new DumpRulesConsoleConverter(withoutRules),
                    new DumpRulesCollectionConsoleConverter(withoutRules),
                    new DumpContainerConsoleConverter()
                }
            };

            if (plainText)
            {
                var plainTextStyles = StyleOptions.Plain;
                plainTextStyles.TableBorderType = TableBorder.Rounded; // Keep rounded table borders
                options.Styles = plainTextStyles;
            }

            if (minimal)
            {
                options.Tables.ShowRowSeparators = false;
                options.Tables.ShowTitles = false;
            }

            return options;
        }
    }

    private sealed record CachedOptions(long RulesVersion, ConsoleDumpOptions Options);

    public static void Serialize(object? value, string? title = null, bool plainText = false, bool minimal = false)
    {
        value.DumpConsole(title, GetOptions(plainText, minimal));
    }
}
