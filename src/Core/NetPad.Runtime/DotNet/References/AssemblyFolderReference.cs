using System.IO;
using NetPad.Exceptions;

namespace NetPad.DotNet.References;

/// <summary>
/// A reference to every assembly in a folder on disk, such as the output folder of a project. What the folder
/// holds is looked at each time the reference is used, so it follows the project as it gains and loses assemblies.
/// </summary>
public class AssemblyFolderReference(string folderPath)
    : Reference(GetTitle(folderPath))
{
    /// <summary>
    /// The path of the folder, without a trailing separator, so that two spellings of one folder are one reference.
    /// </summary>
    public string FolderPath { get; } = Path.TrimEndingDirectorySeparator(
        folderPath ?? throw new ArgumentNullException(nameof(folderPath)));

    public override void EnsureValid()
    {
        if (string.IsNullOrWhiteSpace(FolderPath))
            throw new InvalidReferenceException(this, $"{nameof(FolderPath)} is required.");
    }

    private static string GetTitle(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return "(Unknown)";
        }

        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(folderPath));
        return string.IsNullOrEmpty(name) ? folderPath : name;
    }
}
