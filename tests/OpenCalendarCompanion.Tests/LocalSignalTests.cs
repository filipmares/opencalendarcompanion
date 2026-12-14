using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using Companion;
using Xunit;

namespace OpenCalendarCompanion.Tests;

// These create real objects under Local\ and read the descriptor the kernel actually gave them, so names
// carry a guid and nothing here trusts what the API documentation says the default is.
public class LocalSignalTests
{
    const uint Synchronize = 0x0010_0000;
    const uint EventModifyState = 0x0000_0002, MutexModifyState = 0x0000_0001; // different objects, different bits

    static string Name(string kind) => $@"Local\OpenCompanionTests.{Guid.NewGuid():N}.{kind}";
    static SecurityIdentifier Self => WindowsIdentity.GetCurrent().User!;

    // The ACE this whole step exists to remove: S-1-5-5-x-y is a logon session, so it stands for "any
    // process started in this session", which is the set of programs that could previously quit both
    // companions or hold the single-instance mutex hostage.
    static bool IsSessionSid(SecurityIdentifier sid) => sid.Value.StartsWith("S-1-5-5-", StringComparison.Ordinal);

    [Fact]
    public void TheEventIsNotOpenToTheRestOfTheSession()
    {
        using var handle = LocalSignal.Event(Name("Exit"));

        var aces = KernelAcl.AllowedAces(handle);

        Assert.DoesNotContain(aces, ace => IsSessionSid(ace.Sid));
        Assert.DoesNotContain(aces, ace => ace.Sid.IsWellKnown(WellKnownSidType.WorldSid));
    }

    [Fact]
    public void TheSingleInstanceLockIsNotOpenToTheRestOfTheSession()
    {
        using var mutex = LocalSignal.SingleInstanceLock(Name("SingleInstance"), out var first);

        Assert.True(first);
        var aces = KernelAcl.AllowedAces(mutex);

        Assert.DoesNotContain(aces, ace => IsSessionSid(ace.Sid));
        Assert.DoesNotContain(aces, ace => ace.Sid.IsWellKnown(WellKnownSidType.WorldSid));
    }

    // The owner has to keep what the app uses, or the restriction is a self-inflicted outage.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheOwnerKeepsTheRightsTheAppUses(bool asEvent)
    {
        using WaitHandle handle = asEvent
            ? LocalSignal.Event(Name("Exit"))
            : LocalSignal.SingleInstanceLock(Name("SingleInstance"), out _);

        var mine = Assert.Single(KernelAcl.AllowedAces(handle), ace => ace.Sid == Self);
        var modify = asEvent ? EventModifyState : MutexModifyState;

        Assert.True((mine.AccessMask & Synchronize) != 0, $"no SYNCHRONIZE in 0x{mine.AccessMask:X}");
        Assert.True((mine.AccessMask & modify) != 0, $"no MODIFY_STATE in 0x{mine.AccessMask:X}");
    }

    // Without this the tests above prove nothing: it is the control that shows the readback can tell a
    // restricted object from an unrestricted one, and that the unrestricted one is what the app used to
    // create. Also worth knowing if a future runtime changes its default under us.
    [Fact]
    public void TheRuntimesDefaultLeavesTheSessionInside()
    {
        using var unrestricted = new EventWaitHandle(false, EventResetMode.AutoReset, Name("Exit"));

        Assert.Contains(KernelAcl.AllowedAces(unrestricted), ace => IsSessionSid(ace.Sid));
    }

    // The updater signals a sibling app's exit event through a handle it opened by name. A descriptor that
    // is merely closed would leave both apps un-updatable.
    [Fact]
    public void AHandleOpenedByNameCanStillSignalTheEvent()
    {
        var name = Name("Exit");
        using var mine = LocalSignal.Event(name);

        Assert.True(EventWaitHandle.TryOpenExisting(name, out var sibling));
        using (sibling)
        {
            sibling.Set();

            Assert.True(mine.WaitOne(TimeSpan.FromSeconds(5)));
        }
    }

    [Fact]
    public void ASecondLaunchStillNoticesTheFirst()
    {
        var name = Name("SingleInstance");

        using var firstHandle = LocalSignal.SingleInstanceLock(name, out var firstWasFirst);
        using var secondHandle = LocalSignal.SingleInstanceLock(name, out var secondWasFirst);

        Assert.True(firstWasFirst);
        Assert.False(secondWasFirst);
    }

    // Pinned because it decides what a person sees when a build from before this change is still running:
    // the old object is not merely less privileged, it cannot be opened under the restriction at all.
    // CompanionApp.Run answers that with a sentence instead of a stack trace, and the updater is unaffected
    // either way because TryOpenExisting does a plain permission check rather than verifying options.
    [Fact]
    public void AnObjectFromBeforeTheRestrictionCannotBeOpenedUnderIt()
    {
        var name = Name("Exit");
        using var createdTheOldWay = new EventWaitHandle(false, EventResetMode.AutoReset, name);

        Assert.Throws<WaitHandleCannotBeOpenedException>(() => LocalSignal.Event(name));
    }

    static class KernelAcl
    {
        public sealed record Ace(int Type, uint AccessMask, SecurityIdentifier Sid);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern uint GetSecurityInfo(IntPtr handle, int objectType, int securityInfo,
            out IntPtr owner, out IntPtr group, out IntPtr dacl, out IntPtr sacl, out IntPtr sd);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetAclInformation(IntPtr acl, out AclSize information, int length, int infoClass);

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool GetAce(IntPtr acl, int index, out IntPtr ace);

        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        struct AclSize { public int AceCount, AclBytesInUse, AclBytesFree; }

        public static IReadOnlyList<Ace> AllowedAces(WaitHandle handle)
        {
            const int seKernelObject = 6, daclSecurityInformation = 4, aclSizeInformation = 2;
            var code = GetSecurityInfo(handle.SafeWaitHandle.DangerousGetHandle(), seKernelObject,
                daclSecurityInformation, out _, out _, out var dacl, out _, out var descriptor);
            Assert.Equal(0u, code);
            try
            {
                // A null DACL is not "no permissions", it is "everybody gets everything".
                Assert.NotEqual(IntPtr.Zero, dacl);
                Assert.True(GetAclInformation(dacl, out var size, Marshal.SizeOf<AclSize>(), aclSizeInformation));

                var aces = new List<Ace>(size.AceCount);
                for (var index = 0; index < size.AceCount; index++)
                {
                    Assert.True(GetAce(dacl, index, out var ace));
                    // ACCESS_ALLOWED_ACE: byte type, byte flags, ushort size, uint mask, then the SID.
                    aces.Add(new Ace(Marshal.ReadByte(ace), unchecked((uint)Marshal.ReadInt32(ace, 4)),
                        new SecurityIdentifier(IntPtr.Add(ace, 8))));
                }

                return aces;
            }
            finally { if (descriptor != IntPtr.Zero) LocalFree(descriptor); }
        }
    }
}
