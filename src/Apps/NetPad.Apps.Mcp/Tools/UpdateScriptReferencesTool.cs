using System.ComponentModel;
using ModelContextProtocol.Server;
using NetPad.Apps.Mcp.Dtos;

namespace NetPad.Apps.Mcp.Tools;

[McpServerToolType]
public class UpdateScriptReferencesTool
{
    [McpServerTool(Name = "update_script_references", Destructive = false, Idempotent = true), Description(
         "Add or remove NuGet package references and assembly references on an open script. An assembly " +
         "reference is a .dll file, or a folder (such as a project's build output folder) to reference every " +
         "assembly in it; either brings along the NuGet packages its project depends on. " +
         "Use search_packages to find available packages and get_package_versions to find available versions if needed. " +
         "If a package version is omitted, the latest stable version will be resolved automatically.")]
    public static async Task<string> UpdateScriptReferences(
        NetPadApiClient api,
        [Description("Script ID (GUID)")] string scriptId,
        [Description("NuGet packages to add. Version is optional; latest stable is used if omitted.")]
        PackageInput[]? addPackages = null,
        [Description("NuGet package IDs to remove (e.g. ['Newtonsoft.Json', 'Dapper'])")]
        string[]? removePackages = null,
        [Description("Paths of assembly files or of folders of assemblies to add " +
                     "(e.g. ['/path/to/MyLib.dll', '/path/to/MyProject/bin/Debug/net10.0'])")]
        string[]? addAssemblies = null,
        [Description("Paths of assembly files or of folders of assemblies to remove (e.g. ['/path/to/MyLib.dll'])")]
        string[]? removeAssemblies = null,
        CancellationToken cancellationToken = default)
    {
        if (!Guid.TryParse(scriptId, out var id))
        {
            return "Invalid scriptId format. Expected a GUID.";
        }

        if (addPackages is not { Length: > 0 }
            && removePackages is not { Length: > 0 }
            && addAssemblies is not { Length: > 0 }
            && removeAssemblies is not { Length: > 0 })
        {
            return
                "No changes specified. Provide at least one of: addPackages, removePackages, addAssemblies, removeAssemblies.";
        }

        if (addPackages is { Length: > 0 })
        {
            var (resolved, error) =
                await PackageReferenceHelper.ResolveVersionsAsync(api, addPackages, cancellationToken);
            if (error != null)
            {
                return error;
            }

            addPackages = resolved;
        }

        var script = await api.GetScriptAsync(id, cancellationToken);
        var currentRefs = script.Config?.References ?? [];

        var newRefs = new List<ReferenceDto>(currentRefs);
        var changes = new List<string>();

        if (removePackages is { Length: > 0 })
        {
            var removeSet = new HashSet<string>(removePackages, StringComparer.OrdinalIgnoreCase);
            var removed = newRefs.RemoveAll(r =>
                r.Discriminator == ReferenceDto.PackageReferenceDiscriminator
                && r.PackageId != null && removeSet.Contains(r.PackageId));
            if (removed > 0)
            {
                changes.Add($"removed {removed} package(s)");
            }
        }

        if (removeAssemblies is { Length: > 0 })
        {
            var removeSet = new HashSet<string>(
                removeAssemblies.Select(PackageReferenceHelper.NormalizeAssemblyPath),
                StringComparer.OrdinalIgnoreCase);

            var removed = newRefs.RemoveAll(r =>
                r.AssemblyOrFolderPath != null
                && removeSet.Contains(PackageReferenceHelper.NormalizeAssemblyPath(r.AssemblyOrFolderPath)));

            if (removed > 0)
            {
                changes.Add($"removed {removed} assembly reference(s)");
            }
        }

        if (addPackages is { Length: > 0 })
        {
            foreach (var pkg in addPackages)
            {
                var existing = newRefs.FindIndex(r =>
                    r.Discriminator == ReferenceDto.PackageReferenceDiscriminator
                    && string.Equals(r.PackageId, pkg.Id, StringComparison.OrdinalIgnoreCase));

                if (existing >= 0)
                {
                    if (string.Equals(newRefs[existing].Version, pkg.Version, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    newRefs[existing] = PackageReferenceHelper.CreatePackageRef(pkg);
                    changes.Add($"updated {pkg.Id} to v{pkg.Version}");
                }
                else
                {
                    newRefs.Add(PackageReferenceHelper.CreatePackageRef(pkg));
                    changes.Add($"added {pkg.Id} v{pkg.Version}");
                }
            }
        }

        if (addAssemblies is { Length: > 0 })
        {
            foreach (var asmPath in addAssemblies)
            {
                var alreadyExists = newRefs.Any(r =>
                    r.AssemblyOrFolderPath != null
                    && string.Equals(
                        PackageReferenceHelper.NormalizeAssemblyPath(r.AssemblyOrFolderPath),
                        PackageReferenceHelper.NormalizeAssemblyPath(asmPath),
                        StringComparison.OrdinalIgnoreCase));

                if (alreadyExists)
                {
                    continue;
                }

                var refDto = PackageReferenceHelper.CreateAssemblyRef(asmPath);
                newRefs.Add(refDto);
                // A path that is not there may be a project that is yet to be built, or a mistake. Whether it
                // was taken for a file or for a folder was then a guess from its spelling, so say what was made
                // of it.
                var kind = refDto.Discriminator == ReferenceDto.AssemblyFolderReferenceDiscriminator
                    ? "folder"
                    : "assembly";

                changes.Add(PackageReferenceHelper.PathExists(asmPath)
                    ? $"added {kind} {refDto.Title}"
                    : $"added {kind} {refDto.Title} (nothing exists at '{asmPath}' yet; it was taken to be " +
                      (kind == "folder" ? "a folder" : "an assembly file") + ")");
            }
        }

        if (changes.Count == 0)
        {
            return "No changes needed, references already match the requested state.";
        }

        await api.UpdateScriptReferencesAsync(id, newRefs.ToArray(), cancellationToken);

        return $"Script references updated: {string.Join(", ", changes)}.";
    }
}
