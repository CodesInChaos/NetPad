using NetPad.Plugins.OmniSharp.Features.Common.FileOperation;

namespace NetPad.Plugins.OmniSharp.Features.CodeActions;

public class RunCodeActionResponse
{
    public IEnumerable<FileOperationResponse?>? Changes { get; set; }

    /// <summary>
    /// Why the action was not done, when it was not.
    /// </summary>
    public string? ErrorMessage { get; set; }
}
