using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using OmniKey.Windows.Diffs;
using OmniKey.Windows.ViewModels;
using Xunit;
namespace OmniKey.Windows.Tests;
public sealed class ReviewRegressionTests
{
    private static string Root([CallerFilePath] string here = "") => Path.Combine(Path.GetDirectoryName(here)!, "..");
    [Theory]
    [InlineData("password=\"open sesame\"")]
    [InlineData("{\"api_key\":\"open sesame\"}")]
    [InlineData("'secret': 'open sesame'")]
    [InlineData("access_token=open-sesame")]
    public void RedactsQuotedCredentials(string input)
    {
        Assert.True(ProgressMilestoneText.TrySanitizeReasoning(input, out string text));
        Assert.Contains("[REDACTED]", text); Assert.DoesNotContain("sesame", text);
    }
    [Fact]
    public void HistoryShellErrorStaysFailed() => Assert.True(AgentTimelineSummarizer.TerminalOutputFailed("Tool: shell_script\n\nCOMMAND ERROR: failed"));
    [Fact]
    public void HeaderLikeHunkContentCounts() => Assert.Equal(new DiffLineCounts(1,1,1), DiffLineCounts.From(new[] { "diff --git a/a b/a\n--- a/a\n+++ b/a\n@@ -1 +1 @@\n---counter\n+++counter\n" }));
    [Fact]
    public void OpenedFileMustBelongToCaptureRoot()
    {
        if (!OperatingSystem.IsWindows()) return;
        string parent = Path.Combine(Path.GetTempPath(), "review-handles-" + Guid.NewGuid().ToString("N"));
        string root = Path.Combine(parent, "root"); Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root,"inside.txt"), "inside");
            File.WriteAllText(Path.Combine(parent,"outside.txt"), "outside");
            using (var reader = new StreamReader(WorkspaceFileReader.Open(root, Path.Combine(root,"inside.txt")))) Assert.Equal("inside", reader.ReadToEnd());
            Assert.Throws<IOException>(() => WorkspaceFileReader.Open(root, Path.Combine(parent,"outside.txt")));
        }
        finally { Directory.Delete(parent,true); }
    }
    [Fact]
    public void DiffOnlyUpdatesReuseRealizedRowsAndHistoryDiscoverySamplesModel()
    {
        string source = File.ReadAllText(Path.Combine(Root(),"windows","ViewModels","ChatViewModel.cs"));
        Assert.Contains("Messages[i].TryUpdateChanges(src[i], streaming)", source);
        Assert.Contains("bool runningNow = _model.IsRunning", source);
        Assert.Contains("!_model.IsLoadingSessionHistory", source);
        Assert.Contains("row.IsToolActivity || !string.IsNullOrWhiteSpace(row.ReasoningText)", source);
    }
    [Fact]
    public void ProviderRefreshAndModelUpdatesGuardAgainstStaleState()
    {
        string model = File.ReadAllText(Path.Combine(Root(), "windows", "ChatModel.cs"));
        Assert.Contains("response.Providers.FirstOrDefault(p => p.Provider == provider)", model);
        Assert.Equal(2, model.Split("if (!string.Equals(ActiveAIProvider, provider, StringComparison.Ordinal))").Length - 1);
    }
    [Fact]
    public void SuccessfulAgentAccessSaveRefreshesPersistedBaseline()
    {
        string settings = File.ReadAllText(Path.Combine(Root(), "windows", "ViewModels", "SettingsViewModel.cs"));
        Assert.Equal(2, settings.Split("await RefreshPersistedAgentAccessAsync();").Length - 1);
        Assert.Contains("TerminalAccess = settings.TerminalAccess", settings);
        Assert.Contains("loadedBrowserName = SelectedBrowserName", settings);
    }
    [Fact]
    public void SignInFailureExposesCheckDaemonRetry()
    {
        string license = File.ReadAllText(Path.Combine(Root(), "windows", "ViewModels", "LicenseViewModel.cs"));
        string failure = "Daemon is running, but local sign-in failed.";
        int status = license.IndexOf(failure, StringComparison.Ordinal);
        int retry = license.LastIndexOf("ShowWindowsDaemonInstructions = true", status, StringComparison.Ordinal);
        Assert.InRange(status - retry, 1, 300);
    }
    [Fact]
    public void ReviewFollowupsPreserveRetryAndFailureState()
    {
        string license = File.ReadAllText(Path.Combine(Root(), "windows", "ViewModels", "LicenseViewModel.cs"));
        Assert.Contains("FinishLocalSignInAsync(int port)", license);
        Assert.Contains("windowsDaemonPort = port", license);
        Assert.Contains("if (IsStartingDaemon) return", license);
        string settings = File.ReadAllText(Path.Combine(Root(), "windows", "ViewModels", "SettingsViewModel.cs"));
        Assert.Contains("var state = await _api.FetchAIProvidersAsync();", settings);
        Assert.Contains("Agent access was saved, but reloading it failed", settings);
    }
    [Fact]
    public void MetadataUpdatesAreGuardedAndFocusIsVisible()
    {
        string model = File.ReadAllText(Path.Combine(Root(),"windows","ChatModel.cs"));
        Assert.Contains("if (!_pendingMetadata.Add(key)) return",model);
        Assert.Contains("_pendingMetadata.Remove(key)",model);
        foreach (string file in new[] { "SettingsPage.xaml", "AgentSessionPage.xaml" })
        {
            var doc = XDocument.Load(Path.Combine(Root(),"windows","Views","Pages",file));
            Assert.Contains(doc.Descendants(), e => (string?)e.Attribute("Property") == "IsKeyboardFocusWithin");
        }
    }
    [Fact]
    public void ReviewFollowupsUseRuntimeModelAndOriginatingState()
    {
        string model = File.ReadAllText(Path.Combine(Root(), "windows", "ChatModel.cs"));
        Assert.Contains("ActiveAgentModel = modelId;", model);
        Assert.Contains("runtime?.Model", model);
        Assert.Contains("ReferenceEquals(originatingState, sessionState(activeStateKey))", model);
        Assert.Contains("_resolvingSessionInstructions.Remove(originatingState)", model);
        string vm = File.ReadAllText(Path.Combine(Root(), "windows", "ViewModels", "ChatViewModel.cs"));
        Assert.Contains("AllowConcurrentExecutions = true", vm);
        string daemon = File.ReadAllText(Path.Combine(Root(), "cli", "src", "daemon.ts"));
        Assert.Contains("--scope machine --force", daemon);
    }
    [Fact]
    public void StartupAuthCannotOverrideNewerAuthorization()
    {
        string hotkey = File.ReadAllText(Path.Combine(Root(), "windows", "HotkeyForm.cs"));
        Assert.Contains("_authorizationVersion++;", hotkey);
        Assert.Contains("int authorizationVersion = _authorizationVersion;", hotkey);
        Assert.Equal(3, hotkey.Split("if (authorizationVersion != _authorizationVersion) return;").Length - 1);
        string paste = File.ReadAllText(Path.Combine(Root(), "windows", "AgentPasteTarget.cs"));
        Assert.Contains("GetClipboardSequenceNumber() == ownedClipboardSequence", paste);
        Assert.Contains("if (!pasted", paste);
    }
}
