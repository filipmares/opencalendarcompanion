# Security policy

These apps sign you in to your work Microsoft 365 account and read your calendar, your organization's
directory, your contacts and your OneDrive and SharePoint files with the resulting token. A bug here can hand
someone your mail session, so please report security problems privately rather than as a public issue.

## Reporting a vulnerability

Use [Private vulnerability reporting](https://docs.github.com/en/code-security/how-tos/report-an-issue/configure-security-settings/configuring-private-vulnerability-reporting)
on the [Security tab](https://github.com/shanselman/opencalendarcompanion/security/advisories/new) of this
repository. If that is unavailable, open an issue titled `contact request` and I will send you somewhere
private to write to; please don't describe the problem in the issue itself.

This is a personal project maintained in spare time, so I'd rather you asked for realistic timing than
been let down by a promise: I aim to acknowledge within a few days and to ship a fix or a clear answer
within a couple of weeks. I will not fix something by arguing that it isn't exploitable enough.

## What counts as a security problem here

Anything that gets a token, a session, or calendar or directory data to somewhere it shouldn't go, or that
runs code on an installed machine. The categories below are the ones I most want told about, in rough order
of how fast I'll drop everything for them:

1. **Token or session theft.** Getting an access token, a refresh token, or the WebView2 sign-in profile out
   of the app or off the machine. Including any way to make the app send its bearer token to a host that is
   not a Microsoft 365 endpoint it knows.
2. **Consent and policy bypass.** Any route that reaches data the signed-in user could not get through
   Outlook on the web, or that survives an admin revoking the user's sessions. Note that authenticating as
   Outlook on the web is the intended design, described in the README, not a finding; what *is* a finding is
   the design being defeated further than that.
3. **Code execution.** The updater installs what the latest release contains, so a forged or tampered update
   is the worst case; every executable in it now has to carry the publisher's own Authenticode signature. What
   is still in scope is any way around that check, and anything reachable from the web UI's message bridge -
   which can shell-open a URL, write the clipboard and start an update - or from a calendar invitation or a
   file name that one person outside your tenant sent.
4. **Anything that runs with your ordinary rights and does something you did not ask for**, including the
   named signalling objects these apps use to find each other.

## What I consider known and accepted, for now

- The app has no app registration and takes no consent, so a tenant cannot audit, consent to or revoke it as
  a distinct application. See "What this means for your organization" in the README.
- Calendar and directory content from other people is rendered without a content filter beyond the app's own
  DOM helper. A malicious invitation is in scope for category 3, so a demonstrated problem there is worth
  reporting; "the app displays text other people send me" on its own is the feature.
- All four projects grant `InternalsVisibleTo` to an unsigned `OpenCalendarCompanion.Tests`, so a local
  assembly with that name can reach their internals. Strong-naming would close it; it is recorded rather than
  fixed because exploiting it already requires running code on your machine, and because signing releases may
  make the fix nearly free. If you find a way to use this that does not start from local code execution, that
  is worth reporting.
- An update is accepted when its executables carry a signature that chains to Microsoft's identity-verification
  root and names the publisher this project releases under. That is the anchor, so whoever can publish a
  release under that identity can still ship code: the check refuses somebody else's build, not a decision by
  the person who owns the signing account.
