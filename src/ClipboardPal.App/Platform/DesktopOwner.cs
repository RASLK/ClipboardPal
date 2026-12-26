using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ClipboardPal.Platform;

/// <summary>Excludes concurrent writers before the desktop loads settings or subscribes to global input.</summary>
/// <param name="profile">Canonical profile key shared with the activation pipe</param>
/// <param name="userHome">Local user home, independent of temporary directories and the selected storage device</param>
internal sealed class DesktopOwner(string profile, string userHome)
{
    private static readonly NamedWaitHandleOptions WindowsScope = new()
    {
        CurrentSessionOnly = false,
        CurrentUserOnly = true
    };

    // BSD flock uses the same operation flags on Darwin and Linux.
    private const int Shared = 1;
    private const int Exclusive = 2;
    private const int NonBlocking = 4;
    private const int Unlock = 8;
    private const int Interrupted = 4;
    private const int NoEntry = 2;
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    // Keep ownership outside temporary storage. A cleanup job must not unlink a guard between open and flock.
    internal string UnixGuard
    {
        get
        {
            if (!Path.IsPathFullyQualified(userHome))
            {
                throw new IOException("A local home directory is required for profile ownership.");
            }
            var state = OperatingSystem.IsMacOS()
                ? Path.Combine(
                    path1: userHome,
                    path2: "Library",
                    path3: "Application Support",
                    path4: "ClipboardPal Owners")
                : Path.Combine(userHome, ".local", "state", "ClipboardPal", "owners");
            return Path.Combine(state, DesktopLaunch.UnixIdentity(profile));
        }
    }

    /// <summary>Acquire the desktop lifetime or return null if an existing owner should receive the command.</summary>
    /// <returns>Lifetime handle for the first desktop, or null for a secondary launcher</returns>
    internal IDisposable? TryAcquire()
    {
        if (OperatingSystem.IsWindows())
        {
            var owner = new Mutex(
                initiallyOwned: false,
                name: $"ClipboardPal.{profile}",
                options: WindowsScope,
                createdNew: out var created);
            if (created)
            {
                return owner;
            }
            owner.Dispose();
            return null;
        }

        // .NET's Unix per-user mutex namespace can change with TMPDIR or XDG_RUNTIME_DIR.
        // Never unlink the guard at shutdown. A concurrent launcher may already have the old inode open.
        // Keeping it outside storage also lets a damaged or offline profile start in recovery mode.
        var path = UnixGuard;
        Directory.CreateDirectory(path, PrivateDirectory);
        var directory = OpenDirectory(path) ?? throw new DirectoryNotFoundException();
        try
        {
            var started = Environment.TickCount64;
            while (!TryLock(directory, Exclusive))
            {
                // A read-only --status probe holds a shared lock for the duration of one check.
                // Only an exclusive owner refuses another shared lock. Never forward a command to a probe.
                if (!TryLock(directory, Shared))
                {
                    directory.Dispose();
                    return null;
                }
                // Release before yielding to avoid two starting desktops repeatedly blocking each other's upgrade.
                if (!TryLock(directory, Unlock) || Environment.TickCount64 - started >= 1000)
                {
                    throw new IOException("Profile ownership could not be established.");
                }
                Thread.Sleep(1);
            }
            return directory;
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    /// <summary>Determine whether a writer exists without creating a profile or claiming ownership.</summary>
    /// <returns>True when a desktop owns the profile, including while its activation pipe starts</returns>
    internal bool IsRunning()
    {
        if (OperatingSystem.IsWindows())
        {
            if (!Mutex.TryOpenExisting($"ClipboardPal.{profile}", WindowsScope, out var owner))
            {
                return false;
            }
            owner.Dispose();
            return true;
        }

        using var directory = OpenDirectory(UnixGuard);
        return directory is not null && !TryLock(directory, Shared);
    }

    /// <summary>Reject symlinks and shared directories and close the descriptor across exec.</summary>
    /// <param name="path">Private local guard directory</param>
    /// <returns>An owned descriptor, or null only for an absent directory</returns>
    private static SafeFileHandle? OpenDirectory(string path)
    {
        const int darwinDirectory = 0x100000;
        const int darwinCloseOnExec = 0x1000000;
        const int darwinNoFollow = 0x100;
        const int linuxCloseOnExec = 0x80000;
        var linuxDirectoryNoFollow = RuntimeInformation.ProcessArchitecture is Architecture.Arm or Architecture.Arm64
            ? 0x4000 | 0x8000 : 0x10000 | 0x20000;
        var flags = OperatingSystem.IsMacOS()
            ? darwinDirectory | darwinCloseOnExec | darwinNoFollow
            : linuxDirectoryNoFollow | linuxCloseOnExec;
        while (true)
        {
            var descriptor = open(path, flags);
            if (descriptor >= 0)
            {
                var handle = new SafeFileHandle(descriptor, ownsHandle: true);
                try
                {
                    if (OperatingSystem.IsWindows() || File.GetUnixFileMode(handle) != PrivateDirectory)
                    {
                        throw new IOException("The ownership directory must be private.");
                    }
                    return handle;
                }
                catch
                {
                    handle.Dispose();
                    throw;
                }
            }
            var error = Marshal.GetLastPInvokeError();
            if (error == NoEntry)
            {
                return null;
            }
            if (error != Interrupted)
            {
                throw new IOException("The ownership directory could not be opened.");
            }
        }
    }

    /// <summary>Distinguish a conflicting lock from an unavailable filesystem or a permissions error.</summary>
    /// <param name="directory">Descriptor whose lifetime owns the advisory lock</param>
    /// <param name="operation">Shared for a probe, exclusive for a desktop, or unlock before retry</param>
    /// <returns>False only when another lock prevents the requested operation</returns>
    private static bool TryLock(SafeFileHandle directory, int operation)
    {
        while (flock(directory, operation | NonBlocking) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == (OperatingSystem.IsMacOS() ? 35 : 11)) // EWOULDBLOCK
            {
                return false;
            }
            if (error != Interrupted)
            {
                throw new IOException("The local filesystem did not grant a lock.");
            }
        }
        return true;
    }

    /// <summary>Open an existing directory read-only without creating files.</summary>
    /// <param name="path">UTF-8 guard directory name</param>
    /// <param name="flags">Platform-specific directory and close-on-exec flags</param>
    /// <returns>A file descriptor or minus one with errno set</returns>
    [DllImport("libc", SetLastError = true)]
    private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    /// <summary>Attempt a nonblocking advisory lock on the directory description.</summary>
    /// <param name="directory">Guard directory handle kept alive across the call</param>
    /// <param name="operation">Lock mode combined with LOCK_NB</param>
    /// <returns>Zero on success or minus one with errno set</returns>
    [DllImport("libc", SetLastError = true)]
    private static extern int flock(SafeFileHandle directory, int operation);
}
