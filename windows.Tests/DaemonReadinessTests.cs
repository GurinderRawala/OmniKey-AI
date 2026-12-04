using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace OmniKey.Windows.Tests;

public sealed class DaemonReadinessTests
{
    private static readonly Uri Health = new("http://127.0.0.1:3000/health");

    [Fact]
    public async Task ReadyBackendIsDetectedWithoutRetrying()
    {
        using var handler = new HealthHandler(_ => Response(HttpStatusCode.OK, "{\"status\":\"ok\"}"));
        using var client = new HttpClient(handler);
        Assert.True(await DaemonReadiness.WaitAsync(client, Health, TimeSpan.FromSeconds(5), TimeSpan.Zero));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task RetriesConnectionErrorsAndRejectsInvalidHealthUntilReady()
    {
        using var handler = new HealthHandler(call => call switch
        {
            1 => throw new HttpRequestException("Connection refused"),
            2 => Response(HttpStatusCode.ServiceUnavailable, "{\"status\":\"ok\"}"),
            3 => Response(HttpStatusCode.OK, "<html>not the daemon</html>"),
            4 => Response(HttpStatusCode.OK, "{\"status\":\"starting\"}"),
            _ => Response(HttpStatusCode.OK, "{\"status\":\"ok\"}")
        });
        using var client = new HttpClient(handler);
        Assert.True(await DaemonReadiness.WaitAsync(client, Health, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(1)));
        Assert.Equal(5, handler.Calls);
    }

    [Fact]
    public async Task ReturnsUnavailableWhenAnUnhealthyBackendNeverBecomesReady()
    {
        using var handler = new HealthHandler(_ => Response(HttpStatusCode.ServiceUnavailable, ""));
        using var client = new HttpClient(handler);
        Assert.False(await DaemonReadiness.WaitAsync(client, Health, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(30))
            .WaitAsync(TimeSpan.FromSeconds(5)));
    }

    private static HttpResponseMessage Response(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body) };

    private sealed class HealthHandler(Func<int, HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(Health, request.RequestUri);
            return Task.FromResult(response(++Calls));
        }
    }
}
