using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace DeskFlow.Native;

internal static class ShortcutResolver
{
    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, nint data, uint flags);
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription();
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size);
        void SetWorkingDirectory();
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
    }

    /// <summary>
    /// Reusable STA COM IShellLinkW session to avoid per-file CoCreateInstance overhead during desktop scans.
    /// </summary>
    internal sealed class BatchSession : IDisposable
    {
        private IShellLinkW? link;
        private readonly StringBuilder targetBuf = new(4096);
        private readonly StringBuilder argsBuf = new(4096);
        private readonly StringBuilder dirBuf = new(4096);

        internal ShortcutInfo Read(string path, string kind)
        {
            try
            {
                if (kind == "url") return ReadUrl(path);
                if (kind == "lnk")
                {
                    link ??= CreateShellLink();
                    if (link is null) return new("");
                    ((IPersistFile)link).Load(path, 0);
                    targetBuf.Clear();
                    argsBuf.Clear();
                    dirBuf.Clear();
                    link.GetPath(targetBuf, targetBuf.Capacity, 0, 4);
                    link.GetArguments(argsBuf, argsBuf.Capacity);
                    link.GetWorkingDirectory(dirBuf, dirBuf.Capacity);
                    return new(targetBuf.ToString(), argsBuf.ToString(), dirBuf.ToString());
                }
            }
            catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException)
            {
                // Reset COM instance if a malformed shortcut left it in an unexpected state
                ResetCom();
            }
            return new(kind is "lnk" or "url" ? "" : path);
        }

        private void ResetCom()
        {
            if (link is not null)
            {
                try { Marshal.ReleaseComObject(link); } catch { }
                link = null;
            }
        }

        public void Dispose() => ResetCom();
    }

    internal static ShortcutInfo Read(string path, string kind)
    {
        using var session = new BatchSession();
        return session.Read(path, kind);
    }

    private static ShortcutInfo ReadUrl(string path)
    {
        foreach (string line in File.ReadLines(path))
            if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                return new(line[4..].Trim());
        return new("");
    }

    private static IShellLinkW? CreateShellLink()
    {
        var cls = Type.GetTypeFromCLSID(ClsidShellLink, true);
        return cls is null ? null : Activator.CreateInstance(cls) as IShellLinkW;
    }
}
