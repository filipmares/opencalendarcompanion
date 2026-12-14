using System.Net;
using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

// What a refused calendar request leaves behind. This is where a token with the wrong permissions ends
// up, and whether the app gets over it depends on which status code the API happens to choose - a 401 is
// retried once with a fresh token, a 400 is not, so the bad token is kept until it goes stale. That has
// never been measured, which is why the code records it instead of arguing about it.
public class RefusedRequestTraceTests : IDisposable
{
    const string TokenValue = "cannot-read-calendars";

    readonly string folder = Path.Combine(Path.GetTempPath(), "occ-refused-" + Guid.NewGuid().ToString("N"));

    public RefusedRequestTraceTests()
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, DiagnosticLog.MarkerFileName), "");
        Environment.SetEnvironmentVariable(DiagnosticLog.EnvVar, null);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task ARefusalIsRecordedWithTheStatusCodeThatDecidesWhetherTheAppRecovers(HttpStatusCode code)
    {
        var log = new DiagnosticLog(folder);
        using var client = new HttpClient(new Refusing(code));
        var source = new OutlookRestSource(new OneToken(), client, log);

        await Assert.ThrowsAnyAsync<Exception>(() => source.GetAsync(DateTime.Today, DateTime.Today.AddDays(1)));

        var written = File.ReadAllText(Path.Combine(folder, DiagnosticLog.FolderName, DiagnosticLog.FileName));
        Assert.Contains($"{(int)code} {code}", written);
        Assert.Contains("/api/v2.0/me/calendarview", written);
        // Which is what makes the line safe to ask a stranger to attach to a report: the request that
        // produced it carried a token, and none of it is in the file.
        Assert.DoesNotContain(TokenValue, written);
    }

    [Fact]
    public async Task ASuccessfulRequestIsNotInterestingAndRecordsNothing()
    {
        var log = new DiagnosticLog(folder);
        using var client = new HttpClient(new Answering());
        var source = new OutlookRestSource(new OneToken(), client, log);

        var data = await source.GetAsync(DateTime.Today, DateTime.Today.AddDays(1));

        Assert.Empty(data.Events);
        var written = File.ReadAllText(Path.Combine(folder, DiagnosticLog.FolderName, DiagnosticLog.FileName));
        Assert.DoesNotContain("answered", written);
    }

    sealed class Refusing(HttpStatusCode code) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(new HttpResponseMessage(code));
    }

    sealed class Answering : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var json = path.Contains("mastercategories", StringComparison.OrdinalIgnoreCase)
                ? """{"value":[{"DisplayName":"Work","Color":"Preset0"}]}"""
                : """{"value":[]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") });
        }
    }

    sealed class OneToken : ITokenProvider
    {
        public string Host => "https://outlook.example";
        public Task<string> GetTokenAsync(string resource = TokenResource.Outlook) => Task.FromResult("Bearer " + TokenValue);
        public void Invalidate(string resource = TokenResource.Outlook) { }
    }

    public void Dispose()
    {
        try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }
}
