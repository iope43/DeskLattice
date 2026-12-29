using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static DeskFlow.Native.NativeMethods;

namespace DeskFlow.Native;

/// <summary>
/// Two-tier icon extractor:
/// - Cache hits (valid PNG matching FullPath + LastWriteTicks) decode concurrently off-STA on ThreadPool
///   with zero COM/shell overhead and produce Frozen BitmapSources.
/// - Cache misses enqueue into a priority-aware STA worker (high-priority first-screen visible items first).
/// </summary>
internal sealed class IconExtractorService : IDisposable
{
    private readonly ConcurrentQueue<Action> highJobs = new();
    private readonly ConcurrentQueue<Action> normalJobs = new();
    private readonly AutoResetEvent workSignal = new(false);
    private readonly string cache;
    private volatile bool disposed;

    internal IconExtractorService(string? cacheDirectory = null)
    {
        cache = cacheDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DeskFlow", "icon_cache");

        var worker = new Thread(WorkerLoop) { IsBackground = true, Name = "DeskFlow.ShellIcons" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
    }

    private void WorkerLoop()
    {
        while (true)
        {
            if (highJobs.TryDequeue(out var job) || normalJobs.TryDequeue(out job))
            {
                try { job(); }
                catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); }
                continue;
            }
            if (disposed) break;
            workSignal.WaitOne(100);
        }
    }

    internal Task<BitmapSource?> Get(ScannedDesktopEntry entry, bool highPriority = false)
    {
        if (disposed) return Task.FromResult<BitmapSource?>(null);

        string path = entry.Item.FilePath;
        bool isSelfShortcut = entry.Item.Kind == "lnk" && string.Equals(entry.Item.TargetPath,
            Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) && Environment.ProcessPath is not null;

        if (!isSelfShortcut)
        {
            string? cacheFile = TryGetCacheFilePath(path, entry.LastWriteTicks);
            if (cacheFile is not null && File.Exists(cacheFile))
            {
                // Fast parallel ThreadPool decode for valid cached PNG icons (never blocks STA shell worker!)
                return Task.Run(() =>
                {
                    var cached = TryDecodeCachedPng(cacheFile);
                    if (cached is not null) return cached;
                    return EnqueueShellExtract(entry, highPriority).GetAwaiter().GetResult();
                });
            }
        }

        return EnqueueShellExtract(entry, highPriority);
    }

    internal Task<BitmapSource?> GetParsingPath(string parsingPath, bool highPriority = true)
    {
        if (disposed) return Task.FromResult<BitmapSource?>(null);
        var completion = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() =>
        {
            try
            {
                var icon = LargeIcon(parsingPath);
                icon?.Freeze();
                completion.SetResult(icon);
            }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); completion.SetResult(null); }
        }, highPriority);
        return completion.Task;
    }

    private Task<BitmapSource?> EnqueueShellExtract(ScannedDesktopEntry entry, bool highPriority)
    {
        if (disposed) return Task.FromResult<BitmapSource?>(null);
        var completion = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Enqueue(() =>
        {
            try { completion.SetResult(LoadOnSta(entry)); }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); completion.SetResult(null); }
        }, highPriority);
        return completion.Task;
    }

    private void Enqueue(Action job, bool highPriority)
    {
        if (disposed) return;
        if (highPriority) highJobs.Enqueue(job);
        else normalJobs.Enqueue(job);
        try { workSignal.Set(); } catch { }
    }

    private string? TryGetCacheFilePath(string path, long lastWriteTicks)
    {
        try
        {
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
            return Path.Combine(cache, $"{hash}_{lastWriteTicks}.png");
        }
        catch { return null; }
    }

    private static BitmapSource? TryDecodeCachedPng(string file)
    {
        try
        {
            using var input = File.OpenRead(file);
            var cached = new PngBitmapDecoder(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            cached.Freeze();
            return cached;
        }
        catch (Exception e)
        {
            System.Diagnostics.Trace.WriteLine(e);
            return null;
        }
    }

    private BitmapSource? LoadOnSta(ScannedDesktopEntry entry)
    {
        string path = entry.Item.FilePath;
        // Explorer can cache a generic document for a shortcut even when its target has a valid icon.
        if (entry.Item.Kind == "lnk" && string.Equals(entry.Item.TargetPath,
            Environment.ProcessPath, StringComparison.OrdinalIgnoreCase) && Environment.ProcessPath is { } exe)
        {
            using var appIcon = System.Drawing.Icon.ExtractIcon(exe, 0, 96);
            if (appIcon is not null)
            {
                var bitmap = Imaging.CreateBitmapSourceFromHIcon(appIcon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                bitmap.Freeze();
                return bitmap;
            }
        }

        string? file = TryGetCacheFilePath(path, entry.LastWriteTicks);
        if (file is not null && File.Exists(file))
        {
            var cached = TryDecodeCachedPng(file);
            if (cached is not null) return cached;
        }

        BitmapSource? icon = null;
        try { icon = LargeIcon(path); }
        catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); }
        if (icon is null)
        {
            if (SHGetFileInfoW(path, 0, out var info, Marshal.SizeOf<FileInfoShell>(), 0x100) == 0 || info.Icon == 0)
                return null;
            try { icon = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); }
            finally { DestroyIcon(info.Icon); }
        }
        icon.Freeze();
        if (file is not null)
        {
            try
            {
                Directory.CreateDirectory(cache);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(icon));
                string tmp = file + ".tmp";
                using (var output = File.Create(tmp)) png.Save(output);
                File.Move(tmp, file, overwrite: true);
            }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); }
        }
        return icon;
    }

    private static BitmapSource? LargeIcon(string path)
    {
        if (SHCreateItemFromParsingName(path, 0, typeof(IShellItemImageFactory).GUID, out var factory) < 0) return null;
        try
        {
            if (factory.GetImage(new(96, 96), 4, out var bitmap) < 0 || bitmap == 0) return null;
            try { return FromHBitmapPreservingAlpha(bitmap); }
            finally { DeleteObject(bitmap); }
        }
        finally { Marshal.ReleaseComObject(factory); }
    }

    private static BitmapSource? FromHBitmapPreservingAlpha(nint hBitmap)
    {
        if (GetObjectW(hBitmap, Marshal.SizeOf<BitmapData>(), out var bm) == 0 || bm.Width <= 0 || bm.Height <= 0)
            return null;
        int w = bm.Width, h = bm.Height, stride = w * 4;
        var pixels = new byte[stride * h];
        var header = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            Width = w,
            Height = -h,
            Planes = 1,
            BitCount = 32,
            Compression = 0
        };
        var dc = GetDC(0);
        try
        {
            if (GetDIBits(dc, hBitmap, 0, (uint)h, pixels, ref header, 0) == 0) return null;
        }
        finally
        {
            if (dc != 0) ReleaseDC(0, dc);
        }
        bool hasAlpha = false;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0) { hasAlpha = true; break; }
        }
        var format = hasAlpha ? PixelFormats.Bgra32 : PixelFormats.Bgr32;
        return BitmapSource.Create(w, h, 96, 96, format, null, pixels, stride);
    }

    public void Dispose()
    {
        disposed = true;
        try { workSignal.Set(); } catch { }
        workSignal.Dispose();
    }
}
