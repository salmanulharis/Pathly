using System.Runtime.InteropServices;

namespace Pathly.Core.Native;

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem
{
    void BindToHandler(IntPtr bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid handler, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, out IntPtr result);
    void GetParent(out IShellItem parent);
    [PreserveSig] int GetDisplayName(uint form, [MarshalAs(UnmanagedType.LPWStr)] out string? name);
    void GetAttributes(uint mask, out uint attributes);
    void Compare(IShellItem other, uint hint, out int order);
}

[ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperation
{
    void Advise(IFileOperationProgressSink sink, out uint cookie);
    void Unadvise(uint cookie);
    void SetOperationFlags(FileOperationFlags flags);
    void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
    void SetProgressDialog([MarshalAs(UnmanagedType.Interface)] IOperationsProgressDialog dialog);
    void SetProperties(IntPtr properties);
    void SetOwnerWindow(IntPtr window);
    void ApplyPropertiesToItem(IShellItem item);
    void ApplyPropertiesToItems(IntPtr items);
    void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
    void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
    void MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
    void MoveItems(IntPtr items, IShellItem destination);
    void CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? name, IntPtr sink);
    void CopyItems(IntPtr items, IShellItem destination);
    void DeleteItem(IShellItem item, IntPtr sink);
    void DeleteItems(IntPtr items);
    void NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, IntPtr sink);
    [PreserveSig] int PerformOperations();
    void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
}

[ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")]
internal class FileOperationCoClass;

[Flags]
internal enum FileOperationFlags : uint
{
    Silent = 0x4,
    RenameOnCollision = 0x8,
    NoConfirmation = 0x10,
    AllowUndo = 0x40,
    NoConfirmMkDir = 0x200,
    NoErrorUi = 0x400,
    NoConnectedElements = 0x2000, // don't drag an "x_files" folder along with "x.htm": the user didn't select it
    WantNukeWarning = 0x4000,
    RecycleOnDelete = 0x80000,
    AddUndoRecord = 0x20000000,
}

[ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperationProgressSink
{
    [PreserveSig] int StartOperations();
    [PreserveSig] int FinishOperations(int result);
    [PreserveSig] int PreRenameItem(uint flags, IntPtr item, IntPtr newName);
    [PreserveSig] int PostRenameItem(uint flags, IntPtr item, IntPtr newName, int result, IntPtr created);
    [PreserveSig] int PreMoveItem(uint flags, IShellItem? item, IShellItem? destination, IntPtr newName);
    [PreserveSig] int PostMoveItem(uint flags, IShellItem? item, IShellItem? destination, IntPtr newName, int result, IShellItem? created);
    [PreserveSig] int PreCopyItem(uint flags, IShellItem? item, IShellItem? destination, IntPtr newName);
    [PreserveSig] int PostCopyItem(uint flags, IShellItem? item, IShellItem? destination, IntPtr newName, int result, IShellItem? created);
    [PreserveSig] int PreDeleteItem(uint flags, IShellItem? item);
    [PreserveSig] int PostDeleteItem(uint flags, IShellItem? item, int result, IShellItem? created);
    [PreserveSig] int PreNewItem(uint flags, IntPtr destination, IntPtr newName);
    [PreserveSig] int PostNewItem(uint flags, IntPtr destination, IntPtr newName, IntPtr template, uint attributes, int result, IntPtr created);
    [PreserveSig] int UpdateProgress(uint total, uint soFar);
    [PreserveSig] int ResetTimer();
    [PreserveSig] int PauseTimer();
    [PreserveSig] int ResumeTimer();
}

/// <summary>Replaces the Shell's own progress window, giving byte-level progress and a supported way to cancel.</summary>
[ComImport, Guid("0c9fb851-e5c9-43eb-a370-f0677b13874c"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IOperationsProgressDialog
{
    [PreserveSig] int StartProgressDialog(IntPtr owner, uint flags);
    [PreserveSig] int StopProgressDialog();
    [PreserveSig] int SetOperation(int action);
    [PreserveSig] int SetMode(uint mode);
    [PreserveSig] int UpdateProgress(ulong pointsCurrent, ulong pointsTotal, ulong sizeCurrent, ulong sizeTotal, ulong itemsCurrent, ulong itemsTotal);
    [PreserveSig] int UpdateLocations(IntPtr source, IntPtr target, IntPtr item);
    [PreserveSig] int ResetTimer();
    [PreserveSig] int PauseTimer();
    [PreserveSig] int ResumeTimer();
    [PreserveSig] int GetMilliseconds(out ulong elapsed, out ulong remaining);
    [PreserveSig] int GetOperationStatus(out int status);
}
