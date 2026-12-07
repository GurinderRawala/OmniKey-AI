using System;
using System.IO;

namespace OmniKey.Windows.Diffs;

internal sealed class DiffLayoutPreference
{
    private readonly string _path;
    internal DiffLayoutPreference(string? path = null) => _path = path ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OmniKey", "diff-layout.txt");

    internal string Read()
    {
        try { return File.ReadAllText(_path).Trim() == "split" ? "split" : "unified"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "unified"; }
    }

    internal void Write(string layout)
    {
        if (layout is not ("unified" or "split")) throw new ArgumentException("Invalid diff layout.", nameof(layout));
        try { Directory.CreateDirectory(Path.GetDirectoryName(_path)!); File.WriteAllText(_path, layout); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* A read-only profile must not prevent viewing. */ }
    }
}
