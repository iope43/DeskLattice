using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeskFlow.Native;

internal static class NativeMethods
{
    internal const int GwlExStyle = -20, ToolWindow = 0x80, TopMostStyle = 0x8;
    internal const uint NoSize = 1, NoMove = 2, NoZOrder = 4, NoActivate = 16;
    internal const uint GwHwndPrev = 3;
    internal const uint EventSystemForeground = 0x0003;
    internal const uint EventSystemMinimizeStart = 0x0016;
    internal const uint EventSystemMinimizeEnd = 0x0017;
    internal const uint EventObjectDestroy = 0x8001;
    internal const uint EventObjectShow = 0x8002;
    internal const int DwmwaCloaked = 14;
    internal const uint WinEventOutOfContext = 0x0000;
    internal const uint WinEventSkipOwnProcess = 0x0002;
    internal const uint SsfHideIcons = 0x00004000;
    internal const uint ShellStateHideIconsBit = 1u << 12; // SHELLSTATE.fHideIcons
    internal static readonly nint Top = 0, Bottom = 1, NotTopmost = -2;

    [StructLayout(LayoutKind.Sequential)]
    internal struct WindowPos
    {
        public nint Hwnd, After;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    internal struct ShellState
    {
        public uint Flags1;
        public uint Reserved1, Reserved2, Reserved3;
        public uint Flags2;
        public uint Reserved4, Reserved5, Reserved6;
        public uint Reserved7, Reserved8, Reserved9, Reserved10;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [DllImport("user32")] internal static extern bool EnumWindows(EnumProc proc, nint data);
    internal delegate bool EnumProc(nint hwnd, nint param);
    internal delegate void WinEventProc(nint hook, uint evt, nint hwnd, int obj, int child, uint thread, uint time);

    [DllImport("user32")] internal static extern int GetWindowLongW(nint hwnd, int index);
    [DllImport("user32")] internal static extern int SetWindowLongW(nint hwnd, int index, int value);
    [DllImport("user32", SetLastError = true)] internal static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32")] internal static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32")] internal static extern bool IsWindow(nint hwnd);
    [DllImport("user32")] internal static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] internal static extern bool IsIconic(nint hwnd);
    [DllImport("user32")] internal static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32")] internal static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern int GetClassNameW(nint hwnd, System.Text.StringBuilder name, int size);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern nint FindWindowExW(nint parent, nint after, string cls, string? title);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern uint RegisterWindowMessageW(string message);
    [DllImport("user32")] internal static extern nint SetWinEventHook(uint first, uint last, nint module, WinEventProc callback, uint pid, uint tid, uint flags);
    [DllImport("user32")] internal static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32")] internal static extern nint GetShellWindow();
    [DllImport("user32")] internal static extern nint GetDesktopWindow();
    [DllImport("user32")] internal static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32")] internal static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32")] internal static extern nint GetForegroundWindow();
    [DllImport("user32")] internal static extern nint GetWindow(nint hwnd, uint cmd);
    [DllImport("user32")] internal static extern nint MonitorFromRect(ref Rect rect, int flags);
    [DllImport("user32", CharSet = CharSet.Unicode)] internal static extern bool EnumDisplayDevicesW(string name, int index, ref DisplayDevice device, uint flags);
    [DllImport("shcore")] internal static extern int GetDpiForMonitor(nint monitor, int kind, out uint x, out uint y);
    [DllImport("dwmapi")] internal static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);

    [DllImport("shell32")] internal static extern void SHGetSetSettings(ref ShellState state, uint mask, [MarshalAs(UnmanagedType.Bool)] bool set);
    [DllImport("shell32")] internal static extern int SHGetKnownFolderPath(in Guid id, uint flags, nint token, [MarshalAs(UnmanagedType.LPWStr)] out string path);
    [DllImport("kernel32", CharSet = CharSet.Unicode)]
    internal static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [StructLayout(LayoutKind.Sequential)]
    internal struct FileInformation
    {
        public uint Attributes, CreationLow, CreationHigh, AccessLow, AccessHigh, WriteLow, WriteHigh;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32")] internal static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation information);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct ExecuteInfo
    {
        public int Size;
        public uint Mask;
        public nint Owner;
        public string? Verb, File, Parameters, Directory;
        public int Show;
        public nint Instance, IdList, Class, ClassKey;
        public uint HotKey;
        public nint Icon, Process;
    }
    [DllImport("shell32", CharSet = CharSet.Unicode, SetLastError = true)]
    internal static extern bool ShellExecuteExW(ref ExecuteInfo info);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct FileInfoShell
    {
        public nint Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Display;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }
    [DllImport("shell32", CharSet = CharSet.Unicode)]
    internal static extern nuint SHGetFileInfoW(string path, uint attrs, out FileInfoShell info, int size, uint flags);
    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern int SHCreateItemFromParsingName(string path, nint context, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory factory);
    [DllImport("user32")] internal static extern bool DestroyIcon(nint icon);
    [DllImport("user32")] internal static extern nint GetDC(nint hwnd);
    [DllImport("user32")] internal static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32")] internal static extern bool DeleteObject(nint handle);
    [DllImport("gdi32")] internal static extern int GetObjectW(nint handle, int size, out BitmapData data);
    [DllImport("gdi32")] internal static extern int GetDIBits(nint dc, nint bitmap, uint start, uint lines,
        [Out] byte[] bits, ref BitmapInfoHeader info, uint usage);

    [StructLayout(LayoutKind.Sequential)]
    internal struct BitmapData
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public nint Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, ImageSize;
        public int XPels, YPels;
        public uint ClrUsed, ClrImportant;
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(System.Drawing.Size size, uint flags, out nint bitmap);
    }
}
