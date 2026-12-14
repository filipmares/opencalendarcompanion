using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

// Which tokens the app is willing to use for which service. This is the last of the three checks a captured
// token has to pass - after the origin pair check and the tenant pin - and it is deliberately the weakest of
// the three, because the thing it would need to know cannot be looked up from outside.
public class AudienceEnforcementTests
{
    // The real Outlook token, as recorded from a live tenant by the diagnostics log: audience
    // https://outlook.office.com, page and request host both outlook.cloud.microsoft. Refusing this one is
    // the failure mode to avoid - it would mean an app that never loads a calendar again.
    static readonly string[] MeasuredOutlook = ["https://outlook.office.com"];

    [Fact]
    public void TheTokenARealTenantActuallySendsIsStillUsed()
    {
        var match = M365Origins.AudienceFor(TokenResource.Outlook, MeasuredOutlook);
        Assert.Equal(M365Origins.AudienceMatch.Matches, match);
        Assert.False(OwaTokenProvider.Refuses(match));
    }

    // The case this exists for. A token minted for Graph arriving on an Outlook URL is not an Outlook token:
    // using it as one is the cross-service replay the whole of phase 1 was written to close, and here it is
    // provable rather than guessed, because Graph is one of the services we name.
    [Fact]
    public void ATokenMintedForAnotherOfOurServicesIsRefused()
    {
        var graphToken = new[] { "https://graph.microsoft.com" };
        Assert.Equal(M365Origins.AudienceMatch.Contradicts, M365Origins.AudienceFor(TokenResource.Outlook, graphToken));
        Assert.True(OwaTokenProvider.Refuses(M365Origins.AudienceFor(TokenResource.Outlook, graphToken)));

        // The same holds the other way round: it is the pairing that is wrong, not either token.
        Assert.True(OwaTokenProvider.Refuses(M365Origins.AudienceFor(TokenResource.Graph, MeasuredOutlook)));
    }

    // The half that must not be enforced. Entra hands out audience identifiers that are not URLs and are not
    // enumerable from here, so "we cannot place this audience" says nothing about whether the token is
    // legitimate - and every token whose claims we could not read at all lands here too.
    [Fact]
    public void AnAudienceWeCannotPlaceIsNotAReasonToRefuse()
    {
        foreach (var audiences in new[]
                 {
                     // Both opaque values below are invented for this test. No token seen on a real tenant had
                     // an audience like this - every one measured so far carried a URL, https://outlook.office.com
                     // or https://graph.microsoft.com - so these stand in for the shape we cannot enumerate, not
                     // for a reading. The point they have to keep proving is about us, not about Microsoft: an
                     // audience this code cannot place must not be treated as a contradiction.
                     new[] { "b4bf297257fd2676893947783517fb8f" },
                     new[] { "797f47e7-b858-4a3f-9e67-6b6b6e05465c" },
                     new string[0],                                   // claims we could read, but no audience
                     new[] { "urn:unknown-service" },                 // not a URL at all
                 })
        {
            var match = M365Origins.AudienceFor(TokenResource.Outlook, audiences);
            Assert.Equal(M365Origins.AudienceMatch.Unknown, match);
            Assert.False(OwaTokenProvider.Refuses(match));
        }
    }

    [Fact]
    public void ATenantsClaimsThatCannotBeReadAtAllAreNotAReasonToRefuse()
    {
        Assert.False(OwaTokenProvider.Refuses(M365Origins.AudienceMatch.Unknown));
    }

    // A token valid for several services is valid for all of them, so one audience that fits must win over
    // any number that belong elsewhere - otherwise a consolidated token would be refused by whichever
    // audience happened to be read first.
    [Fact]
    public void OneFittingAudienceOutweighsSeveralForeignOnes()
    {
        var audiences = new[] { "https://graph.microsoft.com", "https://outlook.office.com", "https://presence.teams.microsoft.com" };
        Assert.False(OwaTokenProvider.Refuses(M365Origins.AudienceFor(TokenResource.Outlook, audiences)));
        Assert.False(OwaTokenProvider.Refuses(M365Origins.AudienceFor(TokenResource.Graph, audiences)));
    }

    [Fact]
    public void OnlyContradictionRefusesAndNothingElseDoes()
    {
        Assert.True(OwaTokenProvider.Refuses(M365Origins.AudienceMatch.Contradicts));
        Assert.False(OwaTokenProvider.Refuses(M365Origins.AudienceMatch.Matches));
        Assert.False(OwaTokenProvider.Refuses(M365Origins.AudienceMatch.Unknown));
    }
}
