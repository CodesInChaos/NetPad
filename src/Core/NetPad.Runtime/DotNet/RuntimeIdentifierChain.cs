using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace NetPad.DotNet;

/// <summary>
/// The runtime identifiers (RIDs) that files built for a platform can be picked from, most specific first. For
/// example, on 64-bit Linux: <c>linux-x64</c>, <c>linux</c>, <c>unix-x64</c>, <c>unix</c>, <c>any</c>.
/// </summary>
public static class RuntimeIdentifierChain
{
    private static readonly Lazy<IReadOnlyList<string>> _current = new(() =>
        ReadFromSharedFramework(RuntimeInformation.RuntimeIdentifier)
        ?? Guess(RuntimeInformation.RuntimeIdentifier, RuntimeInformation.IsOSPlatform(OSPlatform.Linux)));

    /// <summary>
    /// The chain for the platform this process is running on.
    /// </summary>
    public static IReadOnlyList<string> Current => _current.Value;

    /// <summary>
    /// Reads the chain .NET itself uses, which the shared framework lists in its own <c>.deps.json</c> file.
    /// </summary>
    private static IReadOnlyList<string>? ReadFromSharedFramework(string runtimeIdentifier)
    {
        return Try.Run(() =>
        {
            var frameworkDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location);
            if (string.IsNullOrEmpty(frameworkDirectory))
            {
                return null;
            }

            var depsFilePath = Path.Combine(frameworkDirectory, "Microsoft.NETCore.App.deps.json");
            if (!File.Exists(depsFilePath))
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(depsFilePath));

            if (!document.RootElement.TryGetProperty("runtimes", out var runtimes)
                || !runtimes.TryGetProperty(runtimeIdentifier, out var fallbacks)
                || fallbacks.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            return (IReadOnlyList<string>)fallbacks.EnumerateArray()
                .Select(fallback => fallback.GetString())
                .OfType<string>()
                .Prepend(runtimeIdentifier)
                .ToArray();
        });
    }

    /// <summary>
    /// Works out the chain from the shape of a runtime identifier, for when .NET's own list can't be read.
    /// </summary>
    /// <param name="runtimeIdentifier">The runtime identifier of the platform.</param>
    /// <param name="isLinux">
    /// Whether the platform is Linux. A .NET that a Linux distribution builds itself names the distribution in its
    /// identifier (<c>ubuntu.24.04-x64</c>), which does not say that it is Linux.
    /// </param>
    internal static IReadOnlyList<string> Guess(string runtimeIdentifier, bool isLinux)
    {
        var chain = new List<string> { runtimeIdentifier };

        var separatorIndex = runtimeIdentifier.LastIndexOf('-');
        if (separatorIndex > 0)
        {
            var os = runtimeIdentifier[..separatorIndex];
            var architecture = runtimeIdentifier[(separatorIndex + 1)..];

            chain.Add(os);

            // A build for one kind of Linux (musl, or a distribution) can also use what was built for Linux in
            // general
            if (os != "linux" && (isLinux || os.StartsWith("linux-", StringComparison.Ordinal)))
            {
                chain.Add($"linux-{architecture}");
                chain.Add("linux");
            }

            if (!os.StartsWith("win", StringComparison.Ordinal))
            {
                chain.Add($"unix-{architecture}");
                chain.Add("unix");
            }
        }

        chain.Add("any");
        chain.Add("base");

        return chain;
    }
}
