using System.Net;
using System.Text;
using Tiger.Commands;
using Xunit;

namespace Tiger.Tests;

public class AzdoDumpRunTests
{
    [Theory]
    [InlineData(71, "Linux x64")]
    [InlineData(72, null)]
    public async Task ResolveRunName_UsesLiveBuildScopedRuns(int runId, string? expected)
    {
        var requests = new List<string>();
        var client = AzdoClient.Create(new Handler(request =>
        {
            requests.Add(request.RequestUri!.AbsoluteUri);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"value":[{"id":71,"name":"Linux x64","totalTests":2,"passedTests":1}]}
                    """, Encoding.UTF8, "application/json"),
            };
        }), "org", "project");

        Assert.Equal(expected, await AzdoDownloadDumpsCommand.ResolveRunNameAsync(client, 123, runId, CancellationToken.None));
        Assert.Equal("""
            https://dev.azure.com/org/project/_apis/test/runs?api-version=7.1&includeRunDetails=true&buildUri=vstfs%3A%2F%2F%2FBuild%2FBuild%2F123
            """, string.Join("\n", requests));
    }

    [Fact]
    public async Task ResolveRunName_PropagatesLiveServiceFailure()
    {
        var client = AzdoClient.Create(new Handler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)), "org", "project");
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            AzdoDownloadDumpsCommand.ResolveRunNameAsync(client, 123, 71, CancellationToken.None));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(send(request));
    }
}
