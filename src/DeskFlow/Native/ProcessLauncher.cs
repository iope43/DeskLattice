using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using static DeskFlow.Native.NativeMethods;

namespace DeskFlow.Native;

internal static class ProcessLauncher
{
    private static async Task Open(ItemRecord item, bool wait)
    {
        var path = item.FilePath;
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException(Services.I18n.T("err.invalid_path"));
        var info = new ExecuteInfo
        {
            Size = Marshal.SizeOf<ExecuteInfo>(),
            Mask = wait ? 0x440u : 0x400u, // SEE_MASK_NOCLOSEPROCESS only for explicit waits
            File = path,
            Directory = Path.GetExtension(path).ToLowerInvariant() is ".bat" or ".cmd"
                ? Path.GetDirectoryName(path) : null,
            Show = 1
        };
        if (!ShellExecuteExW(ref info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (!wait) return;
        if (info.Process == 0) throw new InvalidOperationException(Services.I18n.T("err.no_waitable_process"));
        using var handle = new Microsoft.Win32.SafeHandles.SafeProcessHandle(info.Process, true);
        using var process = System.Diagnostics.Process.GetProcessById((int)GetProcessId(handle));
        if (!await Task.Run(() => process.WaitForInputIdle(30000)))
            throw new TimeoutException(Services.I18n.T("err.wait_idle_timeout"));
    }

    [DllImport("kernel32")]
    private static extern uint GetProcessId(Microsoft.Win32.SafeHandles.SafeProcessHandle process);

    internal static void OpenSystem(Services.SystemItemSpec spec)
    {
        var info = new ExecuteInfo
        {
            Size = Marshal.SizeOf<ExecuteInfo>(),
            Mask = 0x400u,
            File = "explorer.exe",
            Parameters = spec.ParsingPath,
            Show = 1
        };
        if (!ShellExecuteExW(ref info))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    internal static async Task Run(LayoutDocument layout, IEnumerable<LaunchStep> steps)
    {
        foreach (var step in steps.ToArray())
        {
            var name = step.ItemId;
            try
            {
                if (!layout.Items.TryGetValue(step.ItemId, out var item))
                    throw new FileNotFoundException(Services.I18n.T("err.launch_item_missing"));
                name = item.DisplayName;
                if (step.DelayMs > 0) await Task.Delay(step.DelayMs);
                if (step.Wait == "confirm" && MessageBox.Show(Services.I18n.F("dialog.confirm_chain_step", name), Services.I18n.T("stage.pair_launch"), MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                await Open(item, step.Wait == "idle");
            }
            catch (Exception e)
            {
                MessageBox.Show(Services.I18n.F("dialog.launch_failed", name, e.Message), Services.I18n.T("app.title"), MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
    }
}
