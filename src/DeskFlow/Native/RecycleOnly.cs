using System.Runtime.InteropServices;

namespace DeskFlow.Native;

public static class RecycleOnly
{
    private const uint FofxRecycleOnDelete = 0x80000, FofxEarlyFailure = 0x100000, FofNoErrorUi = 0x400,
        FofSilent = 4, FofNoRecursion = 0x1000, FofNoConnectedElements = 0x2000;
    private static readonly Guid ShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, nint bind, in Guid iid, out nint item);

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise();
        void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage();
        void SetProgressDialog();
        void SetProperties();
        void SetOwnerWindow();
        void ApplyPropertiesToItem();
        void ApplyPropertiesToItems();
        void RenameItem();
        void RenameItems();
        void MoveItem();
        void MoveItems();
        void CopyItem();
        void CopyItems();
        void DeleteItem(nint item, [MarshalAs(UnmanagedType.Interface)] IProgressSink sink);
        void DeleteItems();
        void NewItem();
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IProgressSink
    {
        void StartOperations();
        void FinishOperations(int result);
        void PreRenameItem(uint flags, nint item, nint name);
        void PostRenameItem(uint flags, nint item, nint name, int result, nint created);
        void PreMoveItem(uint flags, nint item, nint dest, nint name);
        void PostMoveItem(uint flags, nint item, nint dest, nint name, int result, nint created);
        void PreCopyItem(uint flags, nint item, nint dest, nint name);
        void PostCopyItem(uint flags, nint item, nint dest, nint name, int result, nint created);
        [PreserveSig] int PreDeleteItem(uint flags, nint item);
        void PostDeleteItem(uint flags, nint item, int result, nint created);
        void PreNewItem(uint flags, nint dest, nint name);
        void PostNewItem(uint flags, nint dest, nint name, nint template, uint attrs, int result, nint created);
        void UpdateProgress(uint total, uint done);
        void ResetTimer();
        void PauseTimer();
        void ResumeTimer();
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class Guard(Func<bool> validate) : IProgressSink
    {
        internal bool Completed;
        public int PreDeleteItem(uint flags, nint item)
        {
            const uint recycle = 0x80; // TSF_DELETE_RECYCLE_IF_POSSIBLE
            try { if ((flags & recycle) != 0 && validate()) return 0; }
            catch (Exception) { }
            return unchecked((int)0x80004004); // E_ABORT, including shell fallback to permanent deletion
        }
        public void PostDeleteItem(uint flags, nint item, int result, nint created) => Completed = result == 0 && created != 0;
        public void StartOperations() { }
        public void FinishOperations(int result) { }
        public void PreRenameItem(uint flags, nint item, nint name) { }
        public void PostRenameItem(uint flags, nint item, nint name, int result, nint created) { }
        public void PreMoveItem(uint flags, nint item, nint dest, nint name) { }
        public void PostMoveItem(uint flags, nint item, nint dest, nint name, int result, nint created) { }
        public void PreCopyItem(uint flags, nint item, nint dest, nint name) { }
        public void PostCopyItem(uint flags, nint item, nint dest, nint name, int result, nint created) { }
        public void PreNewItem(uint flags, nint dest, nint name) { }
        public void PostNewItem(uint flags, nint dest, nint name, nint template, uint attrs, int result, nint created) { }
        public void UpdateProgress(uint total, uint done) { }
        public void ResetTimer() { }
        public void PauseTimer() { }
        public void ResumeTimer() { }
    }

    internal static bool TrySend(string path, Func<bool> validate)
    {
        nint item = 0;
        IFileOperation? operation = null;
        try
        {
            if (Path.GetExtension(path).ToLowerInvariant() is not (".lnk" or ".url") ||
                !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
                new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed ||
                !Services.DesktopScanner.Directories().Contains(Path.GetDirectoryName(path), StringComparer.OrdinalIgnoreCase) ||
                !validate()) return false;
            SHCreateItemFromParsingName(path, 0, ShellItem, out item);
            var type = Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"), true)!;
            operation = (IFileOperation)Activator.CreateInstance(type)!;
            operation.SetOperationFlags(FofxRecycleOnDelete | FofxEarlyFailure | FofNoErrorUi |
                FofSilent | FofNoRecursion | FofNoConnectedElements);
            var guard = new Guard(validate);
            operation.DeleteItem(item, guard);
            operation.PerformOperations();
            operation.GetAnyOperationsAborted(out bool aborted);
            return !aborted && guard.Completed;
        }
        catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); return false; }
        finally
        {
            if (item != 0) Marshal.Release(item);
            if (operation != null) Marshal.ReleaseComObject(operation);
        }
    }
}
