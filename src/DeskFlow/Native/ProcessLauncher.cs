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
        if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("无效路径");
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
        if (info.Process == 0) throw new InvalidOperationException("启动器未返回可等待的进程，已停止联动。");
        using var handle = new Microsoft.Win32.SafeHandles.SafeProcessHandle(info.Process, true);
        using var process = System.Diagnostics.Process.GetProcessById((int)GetProcessId(handle));
        if (!await Task.Run(() => process.WaitForInputIdle(30000)))
            throw new TimeoutException("等待窗口就绪超时，已停止联动。");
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
                    throw new FileNotFoundException("未找到启动项");
                name = item.DisplayName;
                if (step.DelayMs > 0) await Task.Delay(step.DelayMs);
                if (step.Wait == "confirm" && MessageBox.Show($"继续启动 {name}？", "联动启动", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
                await Open(item, step.Wait == "idle");
            }
            catch (Exception e)
            {
                MessageBox.Show($"{name} 启动失败\n{e.Message}", "DeskLattice", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
    }
}
