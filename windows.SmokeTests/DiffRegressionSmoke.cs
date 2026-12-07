using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Wpf;
using OmniKey.Windows;
using OmniKey.Windows.Controls;
using OmniKey.Windows.Diffs;
using Wpf.Ui.Appearance;

internal static partial class Program
{
    private static void ExerciseDiffRegressions(App app)
    {
        using var server = new DiffLoopback();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
        var service = new SessionDiffService(http, server.BaseUri);
        string folder = Path.Combine(Path.GetTempPath(), "diff-smoke-" + Guid.NewGuid());
        var preference = new DiffLayoutPreference(Path.Combine(folder, "layout.txt"));
        using var panel = new ChatDiffPanel(service, preference);
        var host = new Window { Content = panel, Width = 850, Height = 600, ShowInTaskbar = false };
        string session = Guid.NewGuid().ToString();
        var browser = (WebView2)panel.FindName("Browser");
        var status = (TextBlock)panel.FindName("Status");
        var picker = (ComboBox)panel.FindName("LayoutPicker");
        var search = (Wpf.Ui.Controls.TextBox)panel.FindName("FileSearch");
        try
        {
            app.Theme.SetPreference(ApplicationTheme.Light); host.Show(); Pump();
            var history = SessionHistory.HydrateTranscript(new() { new() { Role = "assistant", Blocks = new() { new() {
                Kind = "finalAnswer", SessionDiff = new() { id = "sdiff_partial", file_count = 2, repository_count = 1, filesystem = true,
                    coverage = new() { new() { root = "C:/audit", status = "partial" } } } } } } });
            var saved = history.SelectMany(m => m.Blocks).Single(b => b.SessionDiff is not null).SessionDiff!;
            panel.Show(new(session, saved, null, "history"));
            WaitForDiff(() => browser.IsVisible && status.Text.Contains("+12 "+(char)0x2212+"7"));
            if (!server.Paths.Any(p => p.Contains("sdiff_partial"))) throw new Exception("Partial history did not fetch saved snapshot.");
            Console.WriteLine("PASS: real HTTP + WebView2 partial saved history and accurate +12/-7 counts.");

            // A real HTTP response is held until the test explicitly releases it. New edits must not cancel it.
            server.HoldPreviews = true;
            panel.Show(new(session, null, Live(1), "live"));
            WaitForDiff(() => server.Pending.ContainsKey(1));
            panel.Show(new(session, null, Live(2), "live"));
            panel.Show(new(session, null, Live(3), "live"));
            Pump();
            if (server.Pending.ContainsKey(2) || server.Pending.ContainsKey(3)) throw new Exception("Preview did not coalesce.");
            server.Release(1);
            WaitForDiff(() => server.Pending.ContainsKey(3));
            AssertScript("document.body.dataset.revision", "\"1\"");
            server.Release(3);
            WaitForDiff(() => Script("document.body.dataset.revision") == "\"3\"");
            if (server.Revisions.Contains(2)) throw new Exception("Superseded queued revision was fetched.");
            Console.WriteLine("PASS: delayed real HTTP previews finish first frame, then newest pending revision, without starvation.");

            // A different source must cancel the old selection and ignore its late response.
            panel.Show(new(session, null, Live(5), "obsolete"));
            WaitForDiff(() => server.Pending.ContainsKey(5));
            panel.Show(new(session, new() { id = "sdiff_current", file_count = 1, repository_count = 1 }, null, "current"));
            WaitForDiff(() => Script("document.body.dataset.snapshot") == "\"sdiff_current\"");
            server.Release(5); Pump();
            AssertScript("document.body.dataset.snapshot", "\"sdiff_current\"");
            Console.WriteLine("PASS: source switch cancels pending HTTP and ignores stale responses.");
            server.HoldPreviews = false;
            panel.Show(new(session, null, Live(3), "live"));
            WaitForDiff(() => Script("document.body.dataset.revision") == "\"3\"" && (bool)typeof(ChatDiffPanel).GetField("_documentReady", All)!.GetValue(panel)!);
            // Expand All must not force later manual disclosure choices on refresh.
            var expand = (System.Windows.Automation.Provider.IInvokeProvider)new System.Windows.Automation.Peers.ButtonAutomationPeer(
                (Button)panel.FindName("AllFilesButton")).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke);
            expand.Invoke(); Pump(); expand.Invoke(); Pump();
            WaitForDiff(() => (bool)typeof(ChatDiffPanel).GetField("_documentReady", All)!.GetValue(panel)!);
            Script("document.querySelector('[data-file-key=a]').open=false; document.querySelector('.diffs-host').shadowRoot.querySelector('pre').scrollLeft=95; window.scrollTo(0,450); true");
            panel.Show(new(session, null, Live(4), "live"));
            WaitForDiff(() => Script("document.body.dataset.revision") == "\"4\"" && (bool)typeof(ChatDiffPanel).GetField("_documentReady", All)!.GetValue(panel)!);
            AssertScript("document.querySelector('[data-file-key=a]').open", "false");
            AssertScript("document.querySelector('[data-file-key=b]') === null && document.querySelector('[data-file-key=c]').open", "true");
            AssertScript("document.querySelector('.diffs-host').shadowRoot.querySelector('pre').scrollLeft", "95");
            AssertScript("scrollY", "450");
            search.Text = "a.cs"; Pump();
            picker.SelectedIndex = 1;
            WaitForDiff(() => server.Paths.Any(p => p.Contains("layout=split")) && status.Text.Contains("+12 "+(char)0x2212+"7"));
            panel.Show(new(session, new() { id = "sdiff_final", file_count = 2, repository_count = 1 }, null, "live"));
            WaitForDiff(() => server.Paths.Any(p => p.Contains("sdiff_final")) && status.Text.Contains("Saved changes"));
            if (search.Text != "a.cs") throw new Exception("Completion cleared the filter.");
            WaitForDiff(() => (bool)typeof(ChatDiffPanel).GetField("_documentReady", All)!.GetValue(panel)!);
            AssertScript("document.querySelector('[data-file-key=a]').open", "false");
            search.Clear(); Pump();
            int requestsBeforeTheme = server.Paths.Count;
            app.Theme.SetPreference(ApplicationTheme.Dark);
            var background = (System.Windows.Media.SolidColorBrush)panel.FindResource("Nord.EditorBackgroundBrush");
            string effectiveTheme = background.Color.R + background.Color.G + background.Color.B > 384 ? "light" : "dark";
            WaitForDiff(() => server.Paths.Count > requestsBeforeTheme && Script("document.body.dataset.theme") == JsonSerializer.Serialize(effectiveTheme) &&
                (bool)typeof(ChatDiffPanel).GetField("_documentReady", All)!.GetValue(panel)!);
            AssertScript("document.querySelector('[data-file-key=a]').open", "false");
            Console.WriteLine("PASS: real WebView2 scroll/pane/disclosure state, added/removed files, filtered completion and live theme refetch.");

            panel.Show(new(session, new() { id = "sdiff_large", file_count = 1, repository_count = 1 }, null, "large"));
            WaitForDiff(() => Script("document.body.dataset.large") == "\"yes\"" && browser.IsVisible);
            if (server.LargeBytes < 17_000_000) throw new Exception("Large HTTP fixture was not 17 MB.");
            Console.WriteLine($"PASS: real HTTP + WebView2 large valid document ({server.LargeBytes} JSON bytes).");
            panel.Show(new(session, new() { id = "sdiff_overflow", file_count = 1, repository_count = 1 }, null, "overflow"));
            WaitForDiff(() => status.Text.Contains("too large"));
            Console.WriteLine("PASS: real HTTP transport overflow rejected by production service/panel.");

            var emptyLive = new LiveTurnDiff("empty", 1, LiveDiffState.Empty, Array.Empty<GitDiffRepositoryPatch>(), Array.Empty<TurnRootCoverage>());
            panel.Show(new(session, new() { id = "sdiff_incomplete", file_count = 1, repository_count = 1 }, emptyLive, "incomplete"));
            WaitForDiff(() => browser.Visibility == Visibility.Hidden && ((TextBlock)panel.FindName("Notice")).Text == emptyLive.Detail);
            if (status.Text.Contains("could not")) throw new Exception("Legacy 409 with empty live capture showed generic error.");
            panel.Show(new(session, new() { id = "sdiff_incomplete", file_count = 1, repository_count = 1 }, Live(8), "fallback"));
            WaitForDiff(() => Script("document.body.dataset.revision") == "\"8\"" && status.Text.Contains("local capture"));
            Console.WriteLine("PASS: real HTTP legacy 409 shows capture notice without changes and previews available local changes.");

            host.Close(); panel.Dispose();
            using var reopened = new ChatDiffPanel(service, preference);
            if (((ComboBox)reopened.FindName("LayoutPicker")).SelectedIndex != 1) throw new Exception("Layout was not retained after reopening.");
            Console.WriteLine("PASS: recreated WPF panel retains side-by-side layout.");
        }
        finally { host.Close(); if (Directory.Exists(folder)) Directory.Delete(folder, true); }

        string Script(string code) { var t = browser.ExecuteScriptAsync(code); WaitForDiff(() => t.IsCompleted); return t.GetAwaiter().GetResult(); }
        void AssertScript(string code, string expected) { string actual = Script(code); if (actual != expected) throw new Exception($"{code}: expected {expected}, got {actual}"); }
        static LiveTurnDiff Live(int revision) => new("turn", revision, LiveDiffState.Ready,
            new[] { new GitDiffRepositoryPatch { root = "C:/audit", patch = $"diff --git a/a b/a\n--- a/a\n+++ b/a\n@@ -1 +1 @@\n-old\n+{revision}\n" } }, Array.Empty<TurnRootCoverage>());
    }

    private sealed class DiffLoopback : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly ConcurrentQueue<Exception> _errors = new();
        internal readonly ConcurrentDictionary<int, TaskCompletionSource> Pending = new();
        internal readonly ConcurrentBag<int> Revisions = new();
        internal readonly ConcurrentBag<string> Paths = new();
        internal bool HoldPreviews;
        internal int LargeBytes;
        internal Uri BaseUri { get; }
        internal DiffLoopback()
        {
            var port = new TcpListener(IPAddress.Loopback, 0); port.Start(); int number = ((IPEndPoint)port.LocalEndpoint).Port; port.Stop();
            BaseUri = new Uri($"http://127.0.0.1:{number}/"); _listener.Prefixes.Add(BaseUri.AbsoluteUri); _listener.Start();
            _ = Task.Run(async () => { while (!_stop.IsCancellationRequested) { try { var c = await _listener.GetContextAsync(); _ = Handle(c); } catch (Exception) when (_stop.IsCancellationRequested) { break; } } });
        }
        internal void Release(int revision) => Pending[revision].TrySetResult();
        private async Task Handle(HttpListenerContext c)
        {
            try
            {
                string path = c.Request.RawUrl!; Paths.Add(path);
                if (path.Contains("sdiff_incomplete")) { c.Response.StatusCode = 409; c.Response.Close(); return; }
                if (path.Contains("sdiff_overflow")) { c.Response.SendChunked = true; byte[] oversized = new byte[1024 * 1024]; for (int i = 0; i < 97; i++) await c.Response.OutputStream.WriteAsync(oversized); c.Response.Close(); return; }
                int revision = 0;
                if (c.Request.HttpMethod == "POST")
                {
                    using var input = new StreamReader(c.Request.InputStream);
                    using var json = JsonDocument.Parse(await input.ReadToEndAsync());
                    string patch = json.RootElement.GetProperty("repositories")[0].GetProperty("patch").GetString()!;
                    revision = int.Parse(patch.Split('\n').Single(l => l.StartsWith('+') && !l.StartsWith("+++"))[1..]);
                    Revisions.Add(revision);
                    if (HoldPreviews) { var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); Pending[revision] = gate; await gate.Task.WaitAsync(_stop.Token); }
                }
                string theme = c.Request.QueryString["theme"] ?? "light";
                bool large = path.Contains("sdiff_large");
                string snapshot = c.Request.Url!.Segments.Last();
                string html = $"<!doctype html><html><head></head><body data-snapshot='{snapshot}' data-revision='{revision}' data-theme='{theme}' data-large='{(large ? "yes" : "no")}'><section class='repo'>" +
                    "<details class='file' data-file-key='a' open><summary><span class='file-path'>a.cs</span></summary>alpha</details>" +
                    $"<details class='file' data-file-key='{(revision >= 4 ? "c" : "b")}' open><summary>changed.cs</summary>changed</details>" +
                    "<details class='file' data-file-key='wide' open><summary>wide.cs</summary><div class='diffs-host'><template shadowrootmode='open'><pre style='width:200px;overflow:auto'><code style='display:block;width:2000px'>wide</code></pre></template></div></details>" +
                    "</section><div style='height:4000px'></div>" + (large ? "<!--" + new string('"', 3_000_000) + "-->" : "") + "</body></html>";
                string id = c.Request.HttpMethod == "POST" ? "preview_test" : c.Request.Url!.Segments.Last();
                byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { id, html, additions = 12, deletions = 7 }));
                if (large) LargeBytes = bytes.Length;
                c.Response.ContentType = "application/json"; c.Response.ContentLength64 = bytes.Length;
                await c.Response.OutputStream.WriteAsync(bytes); c.Response.Close();
            }
            catch (Exception) when (_stop.IsCancellationRequested) { }
            catch (HttpListenerException) { }
            catch (IOException) { }
            catch (Exception error) { _errors.Enqueue(error); }
        }
        public void Dispose() { _stop.Cancel(); foreach (var gate in Pending.Values) gate.TrySetCanceled(); _listener.Close(); _stop.Dispose(); if (!_errors.IsEmpty) throw new AggregateException("Loopback fixture failed", _errors); }
    }
}
