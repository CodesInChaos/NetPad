using System.Text.Json.Serialization;

namespace NetPad.Apps.Mcp.Dtos;

public class ReferenceDto
{
    public const string PackageReferenceDiscriminator = "PackageReference";
    public const string AssemblyFileReferenceDiscriminator = "AssemblyFileReference";
    public const string AssemblyFolderReferenceDiscriminator = "AssemblyFolderReference";

    [JsonPropertyName("discriminator")]
    public string Discriminator { get; set; } = default!;

    [JsonPropertyName("title")]
    public string? Title { get; set; }

    [JsonPropertyName("packageId")]
    public string? PackageId { get; set; }

    [JsonPropertyName("version")]
    public string? Version { get; set; }

    [JsonPropertyName("assemblyPath")]
    public string? AssemblyPath { get; set; }

    [JsonPropertyName("folderPath")]
    public string? FolderPath { get; set; }

    /// <summary>
    /// The path of an assembly file reference or of a folder reference. <c>null</c> for a package.
    /// </summary>
    [JsonIgnore]
    public string? AssemblyOrFolderPath => Discriminator switch
    {
        AssemblyFileReferenceDiscriminator => AssemblyPath,
        AssemblyFolderReferenceDiscriminator => FolderPath,
        _ => null
    };
}
