namespace Companion;

// Creates the named kernel objects the two companions use to find and signal each other, restricted to the
// account that runs them.
//
// A named object under Local\ is visible to every process in the session, and the descriptor the runtime
// gives it by default grants its rights to three principals: SYSTEM, this user, and the logon session. That
// third one is the problem. It is what lets any other process started in this session - a scheduled task, a
// service that decided to run interactively, anything at all the user ever ran - signal Local\{Id}.Exit to
// quit both companions, or take the single-instance mutex so neither starts again. Not a way to read
// anything, but a way to stop the app and to stop it being fixed.
//
// CurrentUserOnly asks for a descriptor without it: this user with full rights over the object, and
// built-in administrators with read-control. Verified against the kernel object in LocalSignalTests rather
// than assumed from the property's documentation, which describes a default this runtime does not appear to
// apply on Windows. Note that SYSTEM is on the losing side of that trade; nothing here needs a machine-level
// process to signal these, and the Local\ prefix is kept because they are per-session objects.
public static class LocalSignal
{
    static NamedWaitHandleOptions Restricted => new() { CurrentUserOnly = true };

    public static Mutex SingleInstanceLock(string name, out bool first) =>
        new(true, name, Restricted, out first);

    public static EventWaitHandle Event(string name) =>
        new(false, EventResetMode.AutoReset, name, Restricted);
}
