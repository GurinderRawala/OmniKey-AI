using System;
using System.IO;
using System.Threading.Tasks;
using OmniKey.Windows.Updates;

internal static partial class Program
{
    // Opt-in: exercises npm in a disposable prefix. Never writes to the discovered service.
    private static async Task<int> ExerciseNpmStage()
    {
        var identity = await BackendPackageUpdater.IdentifyAsync(new Uri("http://localhost:7071"), default);
        if (!identity.ManagedService) throw new Exception("Expected verified service.");
        Console.WriteLine($"Verified running service owns npm package {identity.InstalledVersion}.");
        string prefix = Directory.CreateTempSubdirectory("omnikey-npm-smoke-").FullName;
        try
        {
            string root = Path.Combine(prefix, "node_modules", "omnikey-cli");
            Directory.CreateDirectory(Path.Combine(root, "dist"));
            Directory.CreateDirectory(Path.Combine(root, "backend-dist"));
            File.WriteAllText(Path.Combine(root, "package.json"), """{"name":"omnikey-cli","version":"1.8.35"}""");
            File.WriteAllText(Path.Combine(root, "dist", "index.js"), "");
            File.WriteAllText(Path.Combine(root, "backend-dist", "index.js"), "");
            var test = new BackendInstallation(root, prefix, "1.8.35", null, true);
            var stage = await BackendPackageUpdater.InstallIsolatedAsync(test, "1.8.37", default);
            if (stage.TryActivate(() => false) || !File.ReadAllText(Path.Combine(root, "package.json")).Contains("1.8.35"))
                throw new Exception("Active package changed while busy.");
            if (!stage.TryActivate(() => true) || !File.ReadAllText(Path.Combine(root, "package.json")).Contains("1.8.37"))
                throw new Exception("Offline activation failed.");
            Console.WriteLine("PASS: isolated npm install, SQLite binding, busy deferral and offline activation.");
            return 0;
        }
        finally { Directory.Delete(prefix, true); }
    }
}
