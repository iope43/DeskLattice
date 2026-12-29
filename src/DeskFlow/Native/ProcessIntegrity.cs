using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace DeskFlow.Native;

internal static class ProcessIntegrity
{
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass,
        nint data, int length, out int required);

    internal static bool CanManageDesktop()
    {
        using var identity = WindowsIdentity.GetCurrent();
        const int tokenIntegrityLevel = 25;
        GetTokenInformation(identity.AccessToken, tokenIntegrityLevel, 0, 0, out int size);
        if (size < IntPtr.Size || size > 4096) return false;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetTokenInformation(identity.AccessToken, tokenIntegrityLevel, buffer, size, out _))
                return false;
            string sid = new SecurityIdentifier(Marshal.ReadIntPtr(buffer)).Value;
            return sid.StartsWith("S-1-16-", StringComparison.Ordinal)
                && int.TryParse(sid.AsSpan(7), out int rid) && rid >= 8192;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
}
