using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OmniKey.Windows.Diffs;
using Xunit;

namespace OmniKey.Windows.Tests;
public sealed class DiffResponseRegressionTests
{
    [Theory]
    [InlineData("partial")][InlineData("late")][InlineData("unavailable")]
    public void ReloadedHistoryCoverageDoesNotHideValidSnapshot(string status)
    {
        string json = $$"""{"id":"sdiff_history","fileCount":1,"repositoryCount":1,"filesystem":true,"coverage":[{"status":"{{status}}"}]}""";
        var saved = JsonSerializer.Deserialize<SavedSessionDiff>(json)!;
        Assert.True(new DiffPanelSelection("session", saved, null).UseSaved);
        saved.recovery_incomplete = true;
        Assert.False(saved.IsViewable);
        saved.recovery_incomplete = false; saved.baseline_unavailable = true;
        Assert.False(saved.IsViewable);
        saved.baseline_unavailable = false; saved.id = "sdiff_../unsafe";
        Assert.False(saved.IsViewable);
    }

    [Fact]
    public async Task DecodesActualCountsAndRejectsMismatchedIdentity()
    {
        using var response = Response("<p>changes</p>");
        var document = await DiffResponseReader.ReadAsync(response, "sdiff_test", default);
        Assert.Equal(12, document.Added); Assert.Equal(7, document.Deleted);
        using var mismatch = Response("<p>changes</p>");
        await Assert.ThrowsAsync<SessionDiffException>(() => DiffResponseReader.ReadAsync(mismatch, "sdiff_other", default));
    }

    [Theory]
    [InlineData(404)][InlineData(409)]
    public async Task RetainsBackendValidityErrors(int status)
    {
        using var response = new HttpResponseMessage((HttpStatusCode)status);
        var error = await Assert.ThrowsAsync<SessionDiffException>(() => DiffResponseReader.ReadAsync(response, "sdiff_test", default));
        Assert.Equal(status == 409, error.IsIncomplete);
    }

    [Fact]
    public async Task AcceptsSeventeenMegabyteJsonAndRejectsHtmlBeyondRendererLimit()
    {
        using var large = Response("<pre>" + new string('"', 3_000_000) + "</pre>");
        Assert.True(large.Content.Headers.ContentLength > 17_000_000);
        var doc = await DiffResponseReader.ReadAsync(large, "sdiff_test", default);
        Assert.Equal(3_000_011, doc.Html.Length);
        using var oversized = Response(new string('a', DiffResponseReader.MaxHtmlBytes + 1));
        await Assert.ThrowsAsync<SessionDiffException>(() => DiffResponseReader.ReadAsync(oversized, "sdiff_test", default));
    }

    [Theory]
    [InlineData(true)][InlineData(false)]
    public async Task RejectsTransportOverflowWithOrWithoutContentLength(bool length)
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new Zeros(DiffResponseReader.MaxResponseBytes + 1L)) };
        if (length) response.Content.Headers.ContentLength = DiffResponseReader.MaxResponseBytes + 1L;
        await Assert.ThrowsAsync<SessionDiffException>(() => DiffResponseReader.ReadAsync(response, "sdiff_test", default));
    }

    [Theory]
    [InlineData("{}")][InlineData("[]")][InlineData("{\"id\":42,\"html\":null}")]
    public async Task RejectsMalformedResponseShape(string json)
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        await Assert.ThrowsAsync<SessionDiffException>(() => DiffResponseReader.ReadAsync(response, "sdiff_test", default));
    }

    [Fact]
    public void LayoutPersistsAcrossInstancesAndInvalidInputIsSafe()
    {
        string dir = Path.Combine(Path.GetTempPath(), "diff-pref-" + Guid.NewGuid());
        string path = Path.Combine(dir, "layout.txt");
        try
        {
            Assert.Equal("unified", new DiffLayoutPreference(path).Read());
            new DiffLayoutPreference(path).Write("split");
            Assert.Equal("split", new DiffLayoutPreference(path).Read());
            File.WriteAllText(path, "unexpected");
            Assert.Equal("unified", new DiffLayoutPreference(path).Read());
            Assert.Throws<ArgumentException>(() => new DiffLayoutPreference(path).Write("invalid"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    private static HttpResponseMessage Response(string html) => new(HttpStatusCode.OK) { Content = new StringContent(
        JsonSerializer.Serialize(new { id = "sdiff_test", html, additions = 12, deletions = 7 }), Encoding.UTF8, "application/json") };

    private sealed class Zeros(long remaining) : Stream
    {
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) { int n = (int)Math.Min(count, remaining); Array.Clear(buffer, offset, n); remaining -= n; return n; }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        { cancellationToken.ThrowIfCancellationRequested(); int n = (int)Math.Min(buffer.Length, remaining); buffer.Span[..n].Clear(); remaining -= n; return ValueTask.FromResult(n); }
        public override void Flush() => throw new NotSupportedException(); public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
