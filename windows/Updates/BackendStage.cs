using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OmniKey.Windows.Updates;

// The npm shims point at the stable package path. Swap complete package trees only
// while the service is stopped. Never run npm against the live module tree.
internal sealed class BackendStage
{
    public BackendInstallation Installation { get; }
    public string Version { get; }
    private readonly string prefix;
    private readonly byte[] digest;
    private string Package => Path.Combine(prefix, "node_modules", "omnikey-cli");

    private BackendStage(BackendInstallation installation, string directory, string version)
    {
        Installation = installation;
        Version = version;
        prefix = directory;
        Validate(Package, version);
        digest = Digest(Package);
    }

    internal static BackendStage Create(BackendInstallation installation, string directory, string version)
    {
        if (!installation.ManagedService || !BackendInstallationPolicy.IsStableVersion(version) ||
            System.Version.Parse(version) <= System.Version.Parse(installation.InstalledVersion))
            throw new InvalidDataException();
        return new(installation, directory, version);
    }

    private static void Validate(string root, string version)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "package.json")));
        if (doc.RootElement.GetProperty("name").GetString() != "omnikey-cli" ||
            doc.RootElement.GetProperty("version").GetString() != version ||
            !File.Exists(Path.Combine(root, "dist", "index.js")) ||
            !File.Exists(Path.Combine(root, "backend-dist", "index.js")) ||
            (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Unexpected npm package.");
    }

    private static byte[] Digest(string root)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Visit(string dir)
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.Ordinal))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException();
                if ((attributes & FileAttributes.Directory) != 0) { Visit(entry); continue; }
                hash.AppendData(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetRelativePath(root, entry))));
                using var input = File.OpenRead(entry);
                hash.AppendData(SHA256.HashData(input));
            }
        }
        Visit(root);
        return hash.GetHashAndReset();
    }

    internal bool TryActivate(Func<bool> stopped)
    {
        if (!stopped()) return false;
        if (!digest.SequenceEqual(Digest(Package))) throw new InvalidDataException("Staged files changed.");
        var live = Installation.PackageRoot;
        var backup = Path.Combine(prefix, "previous");
        Validate(live, Installation.InstalledVersion);
        if (!stopped()) return false;
        Directory.Move(live, backup);
        try { Directory.Move(Package, live); }
        catch { Directory.Move(backup, live); throw; }
        Cleanup(prefix, activated: true);
        return true;
    }

    internal void Discard() => Cleanup(prefix);
    internal static void Cleanup(string directory, bool activated = false)
    {
        if (!Path.GetFileName(directory).StartsWith(".omnikey-stage-", StringComparison.Ordinal) ||
            (!activated && Directory.Exists(Path.Combine(directory, "previous")))) return;
        try { Directory.Delete(directory, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
