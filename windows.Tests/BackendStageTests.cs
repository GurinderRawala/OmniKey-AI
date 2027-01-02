using System;
using System.IO;
using OmniKey.Windows.Updates;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class BackendStageTests
{
    [Theory]
    [InlineData("tamper")]
    [InlineData("restart")]
    [InlineData("changed-installation")]
    [InlineData("success")]
    public void SwapOnlyUntouchedPackagesWhileStopped(string scenario)
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string CreatePackage(string prefix, string version)
            {
                string package = Path.Combine(prefix, "node_modules", "omnikey-cli");
                foreach (var folder in new[] { "dist", "backend-dist" })
                {
                    Directory.CreateDirectory(Path.Combine(package, folder));
                    File.WriteAllText(Path.Combine(package, folder, "index.js"), version);
                }
                File.WriteAllText(Path.Combine(package, "package.json"),
                    System.Text.Json.JsonSerializer.Serialize(new { name = "omnikey-cli", version }));
                return package;
            }
            string live = CreatePackage(root, "1.8.35");
            string temp = Path.Combine(root, ".omnikey-stage-test");
            string candidate = CreatePackage(temp, "1.8.37");
            var stage = BackendStage.Create(new(live, root, "1.8.35", null, true), temp, "1.8.37");
            if (scenario == "tamper") File.WriteAllText(Path.Combine(candidate, "dist", "index.js"), "modified");
            if (scenario == "changed-installation") CreatePackage(root, "1.8.38");
            if (scenario == "restart")
            {
                int calls = 0;
                Assert.False(stage.TryActivate(() => ++calls == 1));
            }
            else if (scenario == "success") Assert.True(stage.TryActivate(() => true));
            else Assert.Throws<InvalidDataException>(() => stage.TryActivate(() => true));
            Assert.Equal(scenario switch { "success" => "1.8.37", "changed-installation" => "1.8.38", _ => "1.8.35" },
                File.ReadAllText(Path.Combine(live, "backend-dist", "index.js")));
        }
        finally { Directory.Delete(root, true); }
    }
}
