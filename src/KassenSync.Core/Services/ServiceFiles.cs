using Microsoft.Win32.SafeHandles;
using System.Security.Principal;

namespace KassenSync.Core.Services;

// The journal and copy status belong to the service even during an interactive SMB job.
internal static class ServiceFiles
{
    internal static void Write(Action write)
    {
        if (OperatingSystem.IsWindows())
            WindowsIdentity.RunImpersonated(SafeAccessTokenHandle.InvalidHandle, write);
        else write();
    }

    internal static FileStream CreateBackup(string path)
    {
        FileStream Create() => new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024, true);
        return OperatingSystem.IsWindows()
            ? WindowsIdentity.RunImpersonated(SafeAccessTokenHandle.InvalidHandle, Create)
            : Create();
    }
}
