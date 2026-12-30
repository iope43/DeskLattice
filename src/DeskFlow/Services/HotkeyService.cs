using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace DeskFlow.Services;

internal sealed class HotkeyService : IDisposable
{
    [DllImport("user32", SetLastError = true)] private static extern bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint key);
    [DllImport("user32")] private static extern bool UnregisterHotKey(nint hwnd, int id);
    private readonly HwndSource source = new(new HwndSourceParameters("DeskFlow.Keys") { ParentWindow = -3, Width = 0, Height = 0 });
    private int current;
    internal string Failure { get; private set; } = I18n.T("err.hotkey_invalid");
    internal string? Registered { get; private set; }

    internal HotkeyService(Action toggle)
    {
        source.AddHook((nint h, int m, nint w, nint l, ref bool handled) =>
        {
            if (m == 0x312 && w == current)
            {
                handled = true;
                source.Dispatcher.InvokeAsync(toggle);
            }
            return 0;
        });
    }

    internal bool Register(string chord)
    {
        if (Registered == chord) return true;
        var parts = chord.Split('+', StringSplitOptions.TrimEntries);
        uint mods = 0x4000;
        foreach (var part in parts.SkipLast(1))
            mods |= part.ToLowerInvariant() switch { "ctrl" => 2u, "shift" => 4u, "alt" => 1u, "win" => 8u, _ => 0u };
        if (mods == 0x4000 || !Enum.TryParse<Key>(parts[^1], true, out var key) || !Enum.IsDefined(key)) return false;
        int next = current == 1 ? 2 : 1;
        if (!RegisterHotKey(source.Handle, next, mods, (uint)KeyInterop.VirtualKeyFromKey(key)))
        {
            Failure = System.Runtime.InteropServices.Marshal.GetLastWin32Error() switch
            {
                1409 => I18n.F("err.hotkey_occupied", chord),
                5 => I18n.T("err.hotkey_denied"),
                var error => I18n.F("err.hotkey_code", error)
            };
            return false;
        }
        if (current != 0) UnregisterHotKey(source.Handle, current);
        current = next;
        Registered = chord;
        return true;
    }

    public void Dispose()
    {
        if (current != 0) UnregisterHotKey(source.Handle, current);
        source.Dispose();
    }
}
