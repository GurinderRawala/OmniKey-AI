using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace OmniKey.Windows.Updates;

internal sealed class UpdatePreferences
{
    // Opt-in: never surprise existing users with a download, npm write, or restart.
    public bool AutomaticallyUpdateWindows { get; set; }
    public bool AutomaticallyUpdateBackend { get; set; }
    public string? DismissedNotification { get; set; }
    public string? LastAutomaticRestartVersion { get; set; }
}

/// <summary>Does not share or rewrite config.json, credentials, or backend configuration.</summary>
internal sealed class UpdatePreferencesStore(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    public UpdatePreferences Load()
    {
        if (!File.Exists(path)) return new();
        // Corruption is surfaced to the UI, not silently overwritten with defaults.
        return JsonSerializer.Deserialize<UpdatePreferences>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException("The update preferences file is empty.");
    }
    public void Save(UpdatePreferences preferences)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(preferences, Options));
            File.Move(temporary, path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

internal static class UpdateNotification
{
    // Progress and periodic polling do not generate a new notification. Ready and failure
    // are important transitions and may notify once even if availability was dismissed.
    // A pending restart belongs to its installed/running pair, not registry availability.
    // New package/running versions still notify; non-restart update keys retain latest version.
    public static string? Key(DesktopUpdateState desktop, string? backendVersion, bool restartRequired, string? installedVersion = null, string? runningVersion = null) =>
        desktop.Phase is UpdatePhase.Available or UpdatePhase.Downloading or UpdatePhase.Ready || (desktop.Phase == UpdatePhase.Failed && desktop.Release is not null)
            || backendVersion is not null || restartRequired
        ? $"{desktop.Release?.Version}:{DesktopKey(desktop.Phase)}|{(restartRequired ? null : backendVersion)}|{restartRequired}" + (restartRequired ? $"|{installedVersion}|{runningVersion}" : "") : null;
    private static string DesktopKey(UpdatePhase phase) => phase switch
    {
        UpdatePhase.Downloading => "Available",
        UpdatePhase.Checking or UpdatePhase.Unknown or UpdatePhase.Current or UpdatePhase.MigrationRequired => "None",
        _ => phase.ToString()
    };
    public static string Title(bool desktop, bool backend) => (desktop, backend) switch
    {
        (true, true) => "Windows app and backend updates",
        (true, false) => "Windows app update",
        (false, true) => "Backend package update",
        _ => "Software updates"
    };
}
