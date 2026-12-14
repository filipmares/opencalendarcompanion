using System.Text.RegularExpressions;

namespace Companion;

// Diagnostics for the one thing no test can reach: a real sign-in on a real tenant. Debug output cannot
// carry that. With no debugger attached, Windows hands Debug.WriteLine to a listener nobody can read
// once the process is gone, so every attempt to collect a live trace here ended with nothing to show for
// it. This writes the same lines to a file that outlives the run, in the folder the app already owns, so
// the person who saw the problem can attach one file to a report instead of describing it.
//
// What it may contain: which Microsoft origins an account used, which ones we refused, tenant
// identifiers, and the shape of the problem. What it may never contain: a token. See Sanitise.
public sealed class DiagnosticLog
{
    public const string EnvVar = "OCC_DEVTOOLS";
    public const string MarkerFileName = "diagnostics.on";

    // Turns the probe on: every request the WebView reports gets a line, whether or not it carries an
    // Authorization header. The normal log can only ever show a request that had a token in it, which makes
    // it useless for the question that keeps coming up - "does Outlook on the web call that host at all?" -
    // because a call without a header leaves no trace and looks identical to a call that never happened.
    // Kept behind its own marker rather than part of diagnostics.on because it is chatty: a loaded Outlook
    // page is dozens of lines a minute.
    public const string ProbeMarkerFileName = "diagnostics.probe";

    public const string FolderName = "diagnostics";
    public const string FileName = "trace.log";
    internal const long SizeCap = 2 * 1024 * 1024;

    // Two shapes, because a trace that captures a token is a larger problem than the bug it documents:
    // the value as it appears in an Authorization header, and a bare JWT in case a token is ever
    // interpolated without its scheme. A sign-in token is long-lived enough to be worth stealing and
    // innocent-looking enough that a person would paste the log into an issue without a second thought.
    static readonly Regex AsHeader = new(@"(Bearer\s+)[A-Za-z0-9\-._~+/]{16,}=*", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex JwtShaped = new(@"[A-Za-z0-9\-_]{8,}\.[A-Za-z0-9\-_]{8,}\.[A-Za-z0-9\-_._]{8,}", RegexOptions.Compiled);

    readonly object gate = new();
    readonly string dataFolder;
    string? path;
    bool broken;

    // A log that will never write, for a caller that has nothing to write it to: keeps the call sites
    // free of null tests without making diagnostics a special case anywhere.
    public static DiagnosticLog None { get; } = new(never: true);

    DiagnosticLog(bool never)
    {
        dataFolder = null!;
        broken = never;
    }

    public static DiagnosticLog For(AppInfo app) => new(app.DataFolder);

    public DiagnosticLog(string dataFolder)
    {
        this.dataFolder = dataFolder;
        lock (gate) TryStart();
    }

    public bool Enabled
    {
        get { lock (gate) return path != null || (!broken && Wanted(dataFolder)); }
    }

    // Where the file is, once enabled, so the UI can name it instead of leaving a person to guess. Named
    // FilePath rather than Path because a member called Path would shadow System.IO.Path in this class.
    public string? FilePath
    {
        get { lock (gate) return path; }
    }

    // Read on every call, like the on-marker, so a probe can be switched on while the app is running - the
    // request worth seeing may only happen once.
    public bool ProbeEnabled
    {
        get { lock (gate) return !broken && path != null && File.Exists(Path.Combine(dataFolder, ProbeMarkerFileName)); }
    }

    public void Line(string message)
    {
        lock (gate)
        {
            // Retrying the switch on every line is what lets somebody turn diagnostics on in a session
            // that is already running. The sign-in that misbehaves often happens once, and a switch that
            // needed a restart would miss exactly the run worth having.
            if (path == null && !broken) TryStart();
            if (path == null) return;
            System.Diagnostics.Debug.WriteLine(message);
            try
            {
                if (new FileInfo(path).Length > SizeCap)
                    File.WriteAllText(path, $"(earlier lines dropped after {SizeCap} bytes)" + Environment.NewLine);
                Append($"[{DateTime.Now:HH:mm:ss}] {Sanitise(message)}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                broken = true;
                path = null;
            }
        }
    }

    void TryStart()
    {
        if (broken || path != null || !Wanted(dataFolder)) return;
        try
        {
            var dir = Path.Combine(dataFolder, FolderName);
            Directory.CreateDirectory(dir);
            path = Path.Combine(dir, FileName);
            // Three subsystems open this log in one process - the token capture, the popup's bridge and the
            // calendar source - so the banner marks a session rather than an object.
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
                Append($"=== diagnostics on at {DateTime.UtcNow:O}. This file holds Microsoft origins and tenant identifiers, never tokens. ===");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A diagnostics file is never worth failing a sign-in over, and the person who would want one
            // is not here to be told why it is missing.
            broken = true;
            path = null;
        }
    }

    void Append(string line) => File.AppendAllText(path!, line + Environment.NewLine);

    // Turning this on has to be possible from a released app, by somebody sitting in front of the machine
    // where the bug happens, without a developer's shell: either an environment variable for a person who
    // has a shell, or a file they can create next to the app's own data. The probe marker starts the same
    // log - asking for the probe is asking for diagnostics.
    internal static bool Wanted(string dataFolder) =>
        Environment.GetEnvironmentVariable(EnvVar) == "1"
        || File.Exists(Path.Combine(dataFolder, MarkerFileName))
        || File.Exists(Path.Combine(dataFolder, ProbeMarkerFileName));

    internal static string Sanitise(string message) => JwtShaped.Replace(AsHeader.Replace(message, "$1[token]"), "[token]");
}
