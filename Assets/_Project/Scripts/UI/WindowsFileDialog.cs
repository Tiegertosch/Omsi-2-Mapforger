using System;
using System.Runtime.InteropServices;
using System.Text;
using OmsiMapEditor.Core.Localization;

namespace OmsiMapEditor.UI
{
    /// <summary>Platform file pickers, with the original Windows filter format shared by both backends.</summary>
    internal static class WindowsFileDialog
    {
        /// <summary>The descriptions of the file types come from the language files; the patterns after them are fixed.</summary>
        public static string GlobalConfigFilter => Loc.T("filedialog.config") + "\0global.cfg\0" + Loc.T("filedialog.all") + "\0*.*\0";
        public static string ProjectFilter => Loc.T("filedialog.project") + "\0*.omproj\0";
        public const string ProjectExtension = "omproj";
        public static string PngFilter => Loc.T("filedialog.png") + "\0*.png\0" + Loc.T("filedialog.all") + "\0*.*\0";
        public static string DirectXFilter => Loc.T("filedialog.directx") + "\0*.x\0" + Loc.T("filedialog.all") + "\0*.*\0";
        public static string HeightMapFilter => Loc.T("filedialog.heightmaps") + "\0*.png;*.tif;*.tiff;*.asc\0" + Loc.T("filedialog.all") + "\0*.*\0";
        public static string GroundTextureFilter => Loc.T("filedialog.groundtextures") + "\0*.bmp;*.tga;*.dds\0";
        public static string PictureFilter => Loc.T("filedialog.pictures") + "\0*.jpg;*.jpeg;*.png;*.bmp;*.tga\0" + Loc.T("filedialog.all") + "\0*.*\0";
        public static string TextFilter => Loc.T("filedialog.text") + "\0*.txt\0" + Loc.T("filedialog.all") + "\0*.*\0";

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private const int OverwritePrompt = 0x00000002;
        private const int NoChangeDirectory = 0x00000008;
        private const int PathMustExist = 0x00000800;
        private const int FileMustExist = 0x00001000;
        private const int ExplorerStyle = 0x00080000;
        private const int MaxFileLength = 32768;
        private const int MaxTitleLength = 1024;

        [StructLayout(LayoutKind.Sequential)]
        private struct OpenFileName
        {
            public int structSize;
            public IntPtr owner;
            public IntPtr instance;
            public IntPtr filter;
            public IntPtr customFilter;
            public int maxCustomFilter;
            public int filterIndex;
            public IntPtr file;
            public int maxFile;
            public IntPtr fileTitle;
            public int maxFileTitle;
            public IntPtr initialDirectory;
            public IntPtr title;
            public int flags;
            public short fileOffset;
            public short fileExtension;
            public IntPtr defaultExtension;
            public IntPtr customData;
            public IntPtr hook;
            public IntPtr templateName;
            public IntPtr reserved;
            public int reservedValue;
            public int flagsEx;
        }

        [DllImport("comdlg32.dll", EntryPoint = "GetOpenFileNameW", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetOpenFileName(IntPtr openFileName);

        [DllImport("comdlg32.dll", EntryPoint = "GetSaveFileNameW", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSaveFileName(IntPtr openFileName);

        [DllImport("comdlg32.dll", EntryPoint = "CommDlgExtendedError", ExactSpelling = true)]
        private static extern uint GetDialogError();

        [DllImport("user32.dll", EntryPoint = "GetForegroundWindow", ExactSpelling = true)]
        private static extern IntPtr GetForegroundWindow();
#endif

        /// <summary>Shows an open dialog. Returns the selected path, or an empty string when cancelled.</summary>
        /// <param name="filter">Pairs of display name and pattern, each terminated by \0.</param>
        /// <param name="initialDirectory">The folder the dialog starts in when it exists; null for the system's choice.</param>
        public static string OpenFile(string title, string filter, string initialDirectory = null)
        {
#if UNITY_EDITOR_LINUX || (UNITY_STANDALONE_LINUX && !UNITY_EDITOR)
            return LinuxFileDialog.OpenFile(title, filter, initialDirectory);
#elif UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
            return Show(false, title, filter, null, null, initialDirectory);
#else
            throw new PlatformNotSupportedException("File dialogs are available on Windows and Linux only.");
#endif
        }

        /// <summary>Shows a save dialog with overwrite confirmation. Returns the path, or an empty string when cancelled.</summary>
        public static string SaveFile(string title, string filter, string defaultExtension, string suggestedFileName)
        {
#if UNITY_EDITOR_LINUX || (UNITY_STANDALONE_LINUX && !UNITY_EDITOR)
            return LinuxFileDialog.SaveFile(title, filter, defaultExtension, suggestedFileName);
#elif UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR)
            return Show(true, title, filter, defaultExtension, suggestedFileName, null);
#else
            throw new PlatformNotSupportedException("File dialogs are available on Windows and Linux only.");
#endif
        }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        private static string Show(bool save, string title, string filter, string defaultExtension, string suggestedFileName, string initialDirectory)
        {
            // GetOpenFileName only treats lpstrInitialDir as a hint (since Windows 7 it prefers the recent-folder list or the desktop on later
            // calls), and a folder in lpstrFile makes it fail with FNERR_INVALIDFILENAME. The item dialog's SetFolder is binding.
            if (!save && StartFolderText(initialDirectory) != null)
            {
                string chosen;
                var hresult = TryShowItemDialog(title, filter, initialDirectory, out chosen);
                if (hresult == 0)
                    return chosen ?? string.Empty;
                if (hresult == unchecked((int)ErrorCancelled))
                    return string.Empty;
                UnityEngine.Debug.LogWarning("The Windows item dialog failed (HRESULT 0x" + hresult.ToString("X8") + "); using the classic file dialog without a binding start folder.");
            }
            var directoryPointer = IntPtr.Zero;
            var filterPointer = IntPtr.Zero;
            var filePointer = IntPtr.Zero;
            var fileTitlePointer = IntPtr.Zero;
            var titlePointer = IntPtr.Zero;
            var extensionPointer = IntPtr.Zero;
            var structurePointer = IntPtr.Zero;

            try
            {
                // The filter list is terminated by an additional empty string.
                filterPointer = AllocateZeroedCopy(filter + "\0");
                filePointer = AllocateZeroedCopy(save ? suggestedFileName : null, MaxFileLength);
                fileTitlePointer = AllocateZeroedCopy(null, MaxTitleLength);
                titlePointer = Marshal.StringToHGlobalUni(title ?? string.Empty);
                if (!string.IsNullOrEmpty(defaultExtension))
                    extensionPointer = Marshal.StringToHGlobalUni(defaultExtension);

                if (!string.IsNullOrEmpty(initialDirectory) && System.IO.Directory.Exists(initialDirectory))
                    directoryPointer = Marshal.StringToHGlobalUni(initialDirectory);
                var flags = ExplorerStyle | PathMustExist | NoChangeDirectory | (save ? OverwritePrompt : FileMustExist);
                var dialog = new OpenFileName
                {
                    structSize = Marshal.SizeOf(typeof(OpenFileName)),
                    owner = GetForegroundWindow(),
                    filter = filterPointer,
                    filterIndex = 1,
                    file = filePointer,
                    maxFile = MaxFileLength,
                    fileTitle = fileTitlePointer,
                    maxFileTitle = MaxTitleLength,
                    title = titlePointer,
                    defaultExtension = extensionPointer,
                    initialDirectory = directoryPointer,
                    flags = flags
                };

                structurePointer = Marshal.AllocHGlobal(dialog.structSize);
                Marshal.StructureToPtr(dialog, structurePointer, false);
                var succeeded = save ? GetSaveFileName(structurePointer) : GetOpenFileName(structurePointer);
                if (succeeded)
                    return Marshal.PtrToStringUni(filePointer);

                var error = GetDialogError();
                if (error != 0)
                    throw new InvalidOperationException("The Windows file dialog failed (CommDlgExtendedError=0x" + error.ToString("X8") + ", " + DescribeDialogError(error) + ").");
                return string.Empty;
            }
            finally
            {
                if (structurePointer != IntPtr.Zero) Marshal.FreeHGlobal(structurePointer);
                if (directoryPointer != IntPtr.Zero) Marshal.FreeHGlobal(directoryPointer);
                if (extensionPointer != IntPtr.Zero) Marshal.FreeHGlobal(extensionPointer);
                if (titlePointer != IntPtr.Zero) Marshal.FreeHGlobal(titlePointer);
                if (fileTitlePointer != IntPtr.Zero) Marshal.FreeHGlobal(fileTitlePointer);
                if (filePointer != IntPtr.Zero) Marshal.FreeHGlobal(filePointer);
                if (filterPointer != IntPtr.Zero) Marshal.FreeHGlobal(filterPointer);
            }
        }

        private const uint ErrorCancelled = 0x800704C7;
        private const uint ForceFileSystem = 0x00000040;
        private const uint SigdnFileSystemPath = 0x80058000;
        private static readonly Guid FileOpenDialogClass = new Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7");
        private static readonly Guid FileOpenDialogInterface = new Guid("d57c7288-d4ad-4768-be02-9d969532d960");
        private static readonly Guid ShellItemInterface = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FilterSpec
        {
            [MarshalAs(UnmanagedType.LPWStr)] public string name;
            [MarshalAs(UnmanagedType.LPWStr)] public string pattern;
        }

        // IFileOpenDialog flattened: IModalWindow and IFileDialog members come first, in the order of shobjidl_core.h (IUnknown is implicit).
        [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr owner);
            void SetFileTypes(uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] FilterSpec[] filters);
            void SetFileTypeIndex(uint index);
            void GetFileTypeIndex(out uint index);
            void Advise(IntPtr events, out uint cookie);
            void Unadvise(uint cookie);
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder(out IShellItem item);
            void GetCurrentSelection(out IShellItem item);
            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string text);
            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);
            void GetResult(out IShellItem item);
            void AddPlace(IShellItem item, int placement);
            void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string extension);
            void Close(int result);
            void SetClientGuid(ref Guid guid);
            void ClearClientData();
            void SetFilter(IntPtr filter);
            void GetResults(out IntPtr items);
            void GetSelectedItems(out IntPtr items);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            void BindToHandler(IntPtr context, ref Guid handler, ref Guid interfaceId, out IntPtr result);
            void GetParent(out IShellItem item);
            void GetDisplayName(uint form, out IntPtr name);
            void GetAttributes(uint mask, out uint attributes);
            void Compare(IShellItem other, uint hint, out int order);
        }

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoCreateInstance(ref Guid classId, IntPtr outer, uint context, ref Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out object result);

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern void CoTaskMemFree(IntPtr pointer);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHCreateItemFromParsingName([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr context, ref Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

        /// <summary>Shows the item-based open dialog in a binding start folder. Returns 0 with the path, or the failing HRESULT (cancel = 0x800704C7).</summary>
        private static int TryShowItemDialog(string title, string filter, string initialDirectory, out string path)
        {
            path = null;
            try
            {
                var classId = FileOpenDialogClass;
                var interfaceId = FileOpenDialogInterface;
                object created;
                var result = CoCreateInstance(ref classId, IntPtr.Zero, 1 /* CLSCTX_INPROC_SERVER */, ref interfaceId, out created);
                if (result != 0 || created == null)
                    return result != 0 ? result : unchecked((int)0x80004005);
                var dialog = (IFileOpenDialog)created;
                try
                {
                    var parts = filter.Split('\0');
                    var specs = new System.Collections.Generic.List<FilterSpec>();
                    for (var index = 0; index + 1 < parts.Length; index += 2)
                    {
                        if (parts[index].Length == 0 && parts[index + 1].Length == 0)
                            break;
                        specs.Add(new FilterSpec { name = parts[index].Trim(), pattern = parts[index + 1] });
                    }
                    if (specs.Count > 0)
                    {
                        dialog.SetFileTypes((uint)specs.Count, specs.ToArray());
                        dialog.SetFileTypeIndex(1);
                    }
                    uint options;
                    dialog.GetOptions(out options);
                    dialog.SetOptions(options | ForceFileSystem | PathMustExist | FileMustExist | NoChangeDirectory);
                    dialog.SetTitle(title ?? string.Empty);

                    var shellItemId = ShellItemInterface;
                    IShellItem folder;
                    result = SHCreateItemFromParsingName(StartFolderText(initialDirectory), IntPtr.Zero, ref shellItemId, out folder);
                    if (result != 0)
                        return result;
                    dialog.SetFolder(folder);
                    Marshal.ReleaseComObject(folder);

                    result = dialog.Show(GetForegroundWindow());
                    if (result != 0)
                        return result;
                    IShellItem item;
                    dialog.GetResult(out item);
                    try
                    {
                        IntPtr name;
                        item.GetDisplayName(SigdnFileSystemPath, out name);
                        try { path = Marshal.PtrToStringUni(name); }
                        finally { CoTaskMemFree(name); }
                    }
                    finally { Marshal.ReleaseComObject(item); }
                    return 0;
                }
                finally { Marshal.ReleaseComObject(dialog); }
            }
            catch (COMException exception)
            {
                return exception.ErrorCode;
            }
            catch (Exception exception) when (exception is DllNotFoundException || exception is EntryPointNotFoundException || exception is InvalidCastException || exception is MarshalDirectiveException || exception is NotSupportedException)
            {
                UnityEngine.Debug.LogWarning("The Windows item dialog is unavailable: " + exception.Message);
                return unchecked((int)0x80004005);
            }
        }

        private static string DescribeDialogError(uint error)
        {
            switch (error)
            {
                case 0x3002: return "FNERR_INVALIDFILENAME";
                case 0x3003: return "FNERR_BUFFERTOOSMALL";
                case 0x3001: return "FNERR_SUBCLASSFAILURE";
                case 0x0002: return "CDERR_INITIALIZATION";
                default: return "see CommDlgExtendedError";
            }
        }

        /// <summary>The start folder as an absolute path with backslashes and a closing separator; null when it does not exist.</summary>
        internal static string StartFolderText(string folder)
        {
            if (string.IsNullOrEmpty(folder) || !System.IO.Directory.Exists(folder))
                return null;
            var full = System.IO.Path.GetFullPath(folder).Replace('/', '\\');
            return full.EndsWith("\\", StringComparison.Ordinal) ? full : full + "\\";
        }

        /// <summary>Allocates a zero-filled UTF-16 buffer and copies the text into it, truncated to leave a terminator.</summary>
        private static IntPtr AllocateZeroedCopy(string text, int minimumCharacters = 0)
        {
            var textBytes = Encoding.Unicode.GetBytes(text ?? string.Empty);
            var byteCount = Math.Max(minimumCharacters * sizeof(char), textBytes.Length + sizeof(char));
            var pointer = Marshal.AllocHGlobal(byteCount);
            Marshal.Copy(new byte[byteCount], 0, pointer, byteCount);
            Marshal.Copy(textBytes, 0, pointer, Math.Min(textBytes.Length, byteCount - sizeof(char)));
            return pointer;
        }
#endif
    }
}
