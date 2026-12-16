namespace NetPad.Tests.Helpers;

public static class ProjectOutputTestHelper
{
    /// <summary>
    /// Lays out the output directory of an app named "App" that uses one package, the way a build leaves it:
    /// <c>App.dll</c>, the package's <c>Dep.dll</c> and <c>App.deps.json</c>. The assemblies are empty files.
    /// </summary>
    /// <param name="directory">The directory to write to. It is created if it does not exist.</param>
    /// <param name="withPackageFile">Whether the package's file is there. The package is in no package folder.</param>
    /// <param name="targetFramework">The framework the app was built for, as a deps file names it.</param>
    /// <param name="runtimeFramework">The framework the app runs on. If set, a runtime config file is written.</param>
    /// <returns>The path of <c>App.dll</c>.</returns>
    public static string WriteAppOutput(
        string directory,
        bool withPackageFile = true,
        string targetFramework = ".NETCoreApp,Version=v9.0",
        string? runtimeFramework = null)
    {
        Directory.CreateDirectory(directory);

        var appPath = Path.Combine(directory, "App.dll");
        File.WriteAllText(appPath, "");

        if (withPackageFile)
        {
            File.WriteAllText(Path.Combine(directory, "Dep.dll"), "");
        }

        File.WriteAllText(
            Path.Combine(directory, "App.deps.json"),
            $$"""
              {
                "runtimeTarget": { "name": "{{targetFramework}}" },
                "targets": {
                  "{{targetFramework}}": {
                    "App/1.0.0": { "dependencies": { "NetPad.Tests.NoSuchPackage": "1.2.3" }, "runtime": { "App.dll": {} } },
                    "NetPad.Tests.NoSuchPackage/1.2.3": { "runtime": { "lib/net9.0/Dep.dll": {} } }
                  }
                },
                "libraries": {
                  "App/1.0.0": { "type": "project" },
                  "NetPad.Tests.NoSuchPackage/1.2.3": { "type": "package", "path": "netpad.tests.nosuchpackage/1.2.3" }
                }
              }
              """);

        if (runtimeFramework != null)
        {
            File.WriteAllText(
                Path.Combine(directory, "App.runtimeconfig.json"),
                $$"""{ "runtimeOptions": { "framework": { "name": "{{runtimeFramework}}", "version": "9.0.0" } } }""");
        }

        return appPath;
    }
}
