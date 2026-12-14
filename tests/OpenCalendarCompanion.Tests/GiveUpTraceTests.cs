using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

// What the log says when a token never arrives. Whoever reads it is trying to tell two failures apart, and
// the sentence the app shows the user does not: "that service isn't available for this account" is shown for
// both.
public class GiveUpTraceTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    static OwaTokenProvider.Captured Token(long epoch, long seq) => new("Bearer t", Now.AddMinutes(30), epoch, seq);

    static string Why(string[] waiting, Dictionary<string, OwaTokenProvider.Captured> captured, long load) =>
        OwaTokenProvider.WhyGaveUp(waiting, captured, load);

    [Fact]
    public void SaysSoWhenNoTokenArrivedAtAll()
    {
        var line = Why([TokenResource.Outlook], [], 1);
        Assert.Contains("no token at all", line);
        Assert.Contains(TokenResource.Outlook, line);
    }

    // What the log says when a load produced Outlook tokens but no Graph call - the quiet run, measured in one
    // of three runs on a real tenant, against two that did make the Graph request. Read plainly, this line says
    // the app never saw a Graph request, which is ours to think about, rather than that the tenant lacks the
    // service, which is not.
    [Fact]
    public void TellsApartAServicetheTenantLacksFromARequestWeNeverSaw()
    {
        var line = Why([TokenResource.Graph], new() { [TokenResource.Outlook] = Token(1, 1) }, 1);
        Assert.Contains($"{TokenResource.Outlook} #1", line);
        Assert.Contains($"nothing yet for {TokenResource.Graph}", line);
    }

    // A token from an earlier load is not an answer to this one, and the line must not claim it as produced.
    [Fact]
    public void ATokenFromAnEarlierLoadIsNotCountedAsProduced()
    {
        var line = Why([TokenResource.Outlook], new() { [TokenResource.Outlook] = Token(epoch: 4, seq: 1) }, 5);
        Assert.Contains("no token at all", line);
        Assert.Contains($"nothing yet for {TokenResource.Outlook}", line);
    }

    // Reached when a cancellation fails waits that were answered in the meantime. The line should still read
    // as a record, not as a failure report with empty fields.
    [Fact]
    public void StillReadsProperlyWhenEverythingArrived()
    {
        var captured = new Dictionary<string, OwaTokenProvider.Captured>
        {
            [TokenResource.Outlook] = Token(1, 1),
            [TokenResource.Graph] = Token(1, 2),
        };
        var line = Why([TokenResource.Outlook, TokenResource.Graph], captured, 1);
        Assert.Contains($"{TokenResource.Outlook} #1", line);
        Assert.Contains($"{TokenResource.Graph} #2", line);
        Assert.DoesNotContain("nothing yet", line);
    }
}
