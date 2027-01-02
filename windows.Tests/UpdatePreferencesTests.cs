using System;
using System.IO;
using OmniKey.Windows.Updates;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class UpdatePreferencesTests
{
    [Fact]
    public void DefaultsAreIndependentAndOptIn()
    {
        var preferences = new UpdatePreferencesStore(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json")).Load();
        Assert.False(preferences.AutomaticallyUpdateWindows);
        Assert.False(preferences.AutomaticallyUpdateBackend);
    }

    [Fact]
    public void PreferencesAndDismissalSurviveReloadWithoutTouchingCredentials()
    {
        var root = Path.Combine(Path.GetTempPath(), "omnikey-update-tests-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        try
        {
            var credentialPath = Path.Combine(root, "config.json");
            File.WriteAllText(credentialPath, "preserve-this");
            var store = new UpdatePreferencesStore(Path.Combine(root, "updates.json"));
            store.Save(new() { AutomaticallyUpdateWindows = true, DismissedNotification = "v1", LastAutomaticRestartVersion = "1.22.10" });
            var restored = store.Load();
            Assert.True(restored.AutomaticallyUpdateWindows);
            Assert.False(restored.AutomaticallyUpdateBackend);
            Assert.Equal("v1", restored.DismissedNotification);
            Assert.Equal("1.22.10", restored.LastAutomaticRestartVersion);
            Assert.Equal("preserve-this", File.ReadAllText(credentialPath));
            Assert.Empty(Directory.GetFiles(root, "*.tmp"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void InvalidPreferencesAreNotSilentlyReplaced()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "invalid");
            Assert.Throws<System.Text.Json.JsonException>(() => new UpdatePreferencesStore(path).Load());
            Assert.Equal("invalid", File.ReadAllText(path));
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(true, false, "Windows app update")]
    [InlineData(false, true, "Backend package update")]
    [InlineData(true, true, "Windows app and backend updates")]
    public void ClearlyDistinguishesComponentNotifications(bool windows, bool backend, string title) =>
        Assert.Equal(title, UpdateNotification.Title(windows, backend));

    [Fact]
    public void ProgressDoesNotRenotifyButReadyAndFailureDo()
    {
        var available = new DesktopUpdateState(UpdatePhase.Available, "Available", new("1.22.10"));
        Assert.Equal(UpdateNotification.Key(available, "1.8.34", false),
            UpdateNotification.Key(available with { Phase = UpdatePhase.Downloading, Progress = 50 }, "1.8.34", false));
        Assert.NotEqual(UpdateNotification.Key(available, null, false),
            UpdateNotification.Key(available with { Phase = UpdatePhase.Ready }, null, false));
        Assert.NotEqual(UpdateNotification.Key(available, null, false),
            UpdateNotification.Key(available with { Phase = UpdatePhase.Failed }, null, false));
    }

    [Fact]
    public void FailedDiscoveryWithoutKnownReleaseDoesNotNotify() =>
        Assert.Null(UpdateNotification.Key(new(UpdatePhase.Failed, "Offline"), null, false));

    [Fact]
    public void CurrentComponentsDoNotNotify() =>
        Assert.Null(UpdateNotification.Key(new(UpdatePhase.Current, "Current"), null, false));
    [Fact]
    public void RegistryFailureAndRecoveryDoNotRepeatUnchangedRestart()
    {
        var state = new DesktopUpdateState(UpdatePhase.Current, "Current");
        var dismissed = UpdateNotification.Key(state, "1.8.36", true, "1.8.35", "1.8.34");
        Assert.Equal(dismissed, UpdateNotification.Key(state, null, true, "1.8.35", "1.8.34"));
        Assert.Equal(dismissed, UpdateNotification.Key(state, "1.8.36", true, "1.8.35", "1.8.34"));
        Assert.NotEqual(dismissed, UpdateNotification.Key(state, "1.8.37", true, "1.8.36", "1.8.34"));
        Assert.NotEqual(dismissed, UpdateNotification.Key(state, null, true, "1.8.35", "1.8.33"));
        Assert.NotEqual(UpdateNotification.Key(state, "1.8.36", false), UpdateNotification.Key(state, "1.8.37", false));
    }}
