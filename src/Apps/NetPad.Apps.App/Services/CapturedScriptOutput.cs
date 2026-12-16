using System.Collections.Generic;
using System.Linq;
using NetPad.Presentation;

namespace NetPad.Services;

/// <summary>
/// The output captured for a script run, up to a maximum size. Not thread-safe.
/// </summary>
internal class CapturedScriptOutput(int maxOutputSize)
{
    private int _outputSize;
    private bool _truncated;

    public List<ScriptOutput> Output { get; } = [];
    public List<string> Errors { get; } = [];

    public void Add(ScriptOutput output)
    {
        // Once the output was truncated, only what does not add output is captured, as long as it fits:
        // replacing or restyling what a dump container shows. Content that would be added to a
        // container is left out, but its update also carries the style of the container.
        if (_truncated)
        {
            if (output.ContainerUpdate == null)
            {
                return;
            }

            if (output.ContainerUpdate.Mode == DumpContainerUpdateMode.Append)
            {
                output = output.WithoutContainerContent();
            }
        }

        var update = output.ContainerUpdate;

        if (output.Kind == ScriptOutputKind.Error)
        {
            Errors.Add(output.Body ?? string.Empty);
            return;
        }

        // Only what a dump container ends up showing is worth capturing, so the updates captured for it
        // that this one supersedes make room for it.
        var superseded = update == null
            ? []
            : Output.Where(o => o.ContainerUpdate is { } earlier && update.Supersedes(earlier)).ToArray();

        var outputSize = _outputSize + SizeOf(output) - superseded.Sum(SizeOf);

        if (outputSize > maxOutputSize)
        {
            if (!_truncated)
            {
                _truncated = true;
                Output.Add(new ScriptOutput(ScriptOutputKind.Result, $"[Output truncated: exceeded {maxOutputSize / 1024}KB limit]"));

                if (update != null)
                {
                    // What is left of the update now that the output is truncated
                    Add(output);
                }
            }

            return;
        }

        foreach (var earlier in superseded)
        {
            Output.Remove(earlier);
        }

        _outputSize = outputSize;
        Output.Add(output);
    }

    private static int SizeOf(ScriptOutput output) => output.Body?.Length ?? 0;
}
