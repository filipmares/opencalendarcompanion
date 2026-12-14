using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

public class FriendlyErrorTests
{
    const string Unreachable = "Couldn't reach Microsoft 365. Check your connection, then try again.";

    [Fact]
    public void ASentenceWrittenForAPersonSurvivesVerbatim() =>
        Assert.Equal("Sign-in was cancelled.", FriendlyError.Message(new UserFacingException("Sign-in was cancelled.")));

    // The wording .NET produces for a timed-out HttpClient names a number from our source code, and the one
    // for a failed status line names an HTTP status. Neither tells the user what to do.
    [Fact]
    public void ATimedOutCallDoesNotReadOutOurOwnTimeoutSetting()
    {
        var error = new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout of 30 seconds elapsing.");

        var message = FriendlyError.Message(error);

        Assert.Equal(Unreachable, message);
        Assert.DoesNotContain("30", message);
    }

    [Theory]
    [InlineData("Response status code does not indicate success: 429 (Too Many Requests).")]
    [InlineData("Response status code does not indicate success: 401 (Unauthorized).")]
    public void AFailedStatusLineBecomesOneSentence(string text) =>
        Assert.Equal(Unreachable, FriendlyError.Message(new HttpRequestException(text, null, HttpStatusCode.TooManyRequests)));

    [Fact]
    public void ANetworkFailureIsStillConnectivity() =>
        Assert.Equal(Unreachable, FriendlyError.Message(new SocketException(10061)));

    [Fact]
    public void AnUnexpectedPayloadIsDescribedRatherThanQuoted() =>
        Assert.Contains("answered in a way we didn't expect",
            FriendlyError.Message(new JsonException("'<' is an invalid start of a value. LineNumber: 0 | BytePositionInLine: 0.")));

    // A hand-written message is recognised by its type, not by InvalidOperationException being a plausible
    // candidate. An InvalidOperationException from a bug of ours must not print its own text either.
    [Fact]
    public void AnOrdinaryInvalidOperationIsNotTreatedAsHandwritten() =>
        Assert.DoesNotContain("Collection",
            FriendlyError.Message(new InvalidOperationException("Collection was modified; enumeration operation may not execute.")));

    [Fact]
    public void OurOwnBugsSayNothingAboutOurOwnParameters()
    {
        var message = FriendlyError.Message(new ArgumentNullException("q", "Value cannot be null. (Parameter 'q')"));

        Assert.StartsWith("Something went wrong", message);
        Assert.DoesNotContain("Parameter", message);
        Assert.DoesNotContain("null", message, StringComparison.OrdinalIgnoreCase);
    }

    // What the by-type mapping is really for: nothing the exception happens to carry reaches the output.
    // A message can hold a full request URL, and that is the sort of thing a future change adds to an
    // exception by accident rather than on purpose.
    [Fact]
    public void NothingTheExceptionCarriesReachesTheSentence()
    {
        var leaky = new HttpRequestException(
            "Request to https://outlook.office.com/api/v2.0/me/events failed with Authorization: Bearer eyJhbGciOi.secsig for tenant 8a1b2c3d-4e5f-6a7b-8c9d-0e1f2a3b4c5d");

        var message = FriendlyError.Message(leaky);

        Assert.Equal(Unreachable, message);
        Assert.DoesNotContain("eyJhbGciOi", message);
        Assert.DoesNotContain("8a1b2c3d", message);
        Assert.DoesNotContain("outlook.office.com", message);
    }
}
