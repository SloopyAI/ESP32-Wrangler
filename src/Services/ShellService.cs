using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using ESP32_Wrangler.Models;

namespace ESP32_Wrangler.Services
{
    public static class ShellService
    {
        #region Shell P/Invoke & COM
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public struct SHELLEXECUTEINFO
        {
            public int cbSize;
            public uint fMask;
            public IntPtr hwnd;

            [MarshalAs(UnmanagedType.LPTStr)]
            public string lpVerb;

            [MarshalAs(UnmanagedType.LPTStr)]
            public string lpFile;

            [MarshalAs(UnmanagedType.LPTStr)]
            public string lpParameters;

            [MarshalAs(UnmanagedType.LPTStr)]
            public string lpDirectory;

            public int nShow;
            public IntPtr hInstApp;
            public IntPtr lpIDList;

            [MarshalAs(UnmanagedType.LPTStr)]
            public string lpClass;

            public IntPtr hkeyClass;
            public uint dwHotKey;
            public IntPtr hIcon;
            public IntPtr hProcess;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Auto)]
        static extern bool ShellExecuteEx(ref SHELLEXECUTEINFO lpExecInfo);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHParseDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr bindingContext, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHCreateDataObject(IntPtr pidlFolder, uint cidl, [In, MarshalAs(UnmanagedType.LPArray)] IntPtr[] apidl, System.Runtime.InteropServices.ComTypes.IDataObject? pdtInner, ref Guid riid, out System.Runtime.InteropServices.ComTypes.IDataObject ppdtobj);

        [DllImport("shell32.dll")]
        public static extern void ILFree(IntPtr pidl);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SHMultiFileProperties(System.Runtime.InteropServices.ComTypes.IDataObject pdtobj, uint dwFlags);

        [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellFolder
        {
            [PreserveSig]
            int ParseDisplayName(IntPtr hwnd, IntPtr pbc, [MarshalAs(UnmanagedType.LPWStr)] string pszDisplayName, ref uint pchEaten, out IntPtr ppidl, ref uint pdwAttributes);

            [PreserveSig]
            int EnumObjects(IntPtr hwnd, uint grfFlags, out IntPtr ppenumIDList);

            [PreserveSig]
            int BindToObject(IntPtr pidl, IntPtr pbc, [In] ref Guid riid, out IShellFolder ppv);
        }

        [DllImport("shell32.dll")]
        public static extern int SHGetDesktopFolder(out IShellFolder ppshf);
        #endregion

        public static void ShowLocalProperties(Window owner, List<FileItem> selectedItems)
        {
            if (selectedItems == null || selectedItems.Count == 0)
            {
                return;
            }

            if (selectedItems.Count == 1)
            {
                var item = selectedItems[0];
                SHELLEXECUTEINFO info = new SHELLEXECUTEINFO();
                info.cbSize = Marshal.SizeOf(info);
                info.lpVerb = "properties";
                info.lpFile = item.Path;
                info.nShow = 5; // SW_SHOW
                info.fMask = 0x0000000c; // SEE_MASK_INVOKEIDLIST
                ShellExecuteEx(ref info);
            }
            else
            {
                string? parentDir = Path.GetDirectoryName(selectedItems[0].Path);
                if (string.IsNullOrEmpty(parentDir))
                {
                    return;
                }

                IntPtr parentPidl = IntPtr.Zero;
                List<IntPtr> relativePidls = new List<IntPtr>();
                IShellFolder? desktop = null;
                IShellFolder? parentFolder = null;

                try
                {
                    if (SHGetDesktopFolder(out desktop) != 0)
                    {
                        return;
                    }

                    if (SHParseDisplayName(parentDir, IntPtr.Zero, out parentPidl, 0, out _) != 0)
                    {
                        return;
                    }

                    Guid iidShellFolder = new Guid("000214E6-0000-0000-C000-000000000046");
                    if (desktop.BindToObject(parentPidl, IntPtr.Zero, ref iidShellFolder, out parentFolder) != 0)
                    {
                        return;
                    }

                    foreach (var item in selectedItems)
                    {
                        uint eaten = 0;
                        uint attr = 0;
                        if (parentFolder.ParseDisplayName(IntPtr.Zero, IntPtr.Zero, Path.GetFileName(item.Path), ref eaten, out IntPtr relPidl, ref attr) == 0)
                        {
                            relativePidls.Add(relPidl);
                        }
                    }

                    if (relativePidls.Count > 0)
                    {
                        Guid iidDataObject = new Guid("0000010e-0000-0000-C000-000000000046");
                        if (SHCreateDataObject(parentPidl, (uint)relativePidls.Count, relativePidls.ToArray(), null, ref iidDataObject, out System.Runtime.InteropServices.ComTypes.IDataObject comDataObject) == 0)
                        {
                            SHMultiFileProperties(comDataObject, 0);
                        }
                    }
                }
                finally
                {
                    if (parentPidl != IntPtr.Zero)
                    {
                        ILFree(parentPidl);
                    }

                    foreach (var p in relativePidls)
                    {
                        ILFree(p);
                    }

                    if (parentFolder != null)
                    {
                        Marshal.ReleaseComObject(parentFolder);
                    }

                    if (desktop != null)
                    {
                        Marshal.ReleaseComObject(desktop);
                    }
                }
            }
        }

        public static void ShowEsp32Properties(Window owner, List<FileItem> selectedItems)
        {
            if (selectedItems == null || selectedItems.Count == 0)
            {
                return;
            }

            long totalSize = 0;
            int fileCount = 0;
            int folderCount = 0;

            foreach (var item in selectedItems)
            {
                if (item.IsDirectory)
                {
                    folderCount++;
                }
                else
                {
                    fileCount++;
                }

                totalSize += item.Size;
            }

            string msg = selectedItems.Count == 1 
                ? $"Item: {selectedItems[0].Name}\n\n" 
                : $"Selected Items: {selectedItems.Count}\n\n";

            if (fileCount > 0)
            {
                msg += $"Files: {fileCount}\n";
            }

            if (folderCount > 0)
            {
                msg += $"Folders: {folderCount}\n";
            }

            msg += $"\nTotal Size: {FormatSize(totalSize)}";

            ModernMessageBox.Show(owner, msg, "ESP32 Selection Properties", ModernMessageBox.IconType.Question);
        }

        public static string FormatSize(long bytes)
        {
            if (bytes >= 1024 * 1024)
            {
                return (bytes / (1024.0 * 1024.0)).ToString("N2") + " MB";
            }

            if (bytes >= 1024)
            {
                return (bytes / 1024.0).ToString("N2") + " KB";
            }

            return bytes + " B";
        }

        public static long GetDirectorySize(string folderPath)
        {
            if (!Directory.Exists(folderPath))
            {
                return 0;
            }

            long size = 0;
            foreach (string file in Directory.GetFiles(folderPath, "*", SearchOption.AllDirectories))
            {
                size += new FileInfo(file).Length;
            }

            return size;
        }

        public static void CopyDirectory(string source, string dest)
        {
            Directory.CreateDirectory(dest);

            foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(dir.Replace(source, dest));
            }

            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                File.Copy(file, file.Replace(source, dest), true);
            }
        }

        public static bool SafeIO(Action action, string actionName, string targetPath, out string? errorMessage)
        {
            errorMessage = null;
            try
            {
                action();
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                errorMessage = $"Access denied: '{Path.GetFileName(targetPath)}' is read-only or in use.";
            }
            catch (IOException ex)
            {
                errorMessage = $"{actionName} failed: {ex.Message}";
            }
            catch (Exception ex)
            {
                errorMessage = $"{actionName} failed: {ex.Message}";
            }
            return false;
        }

        private static void ClearReadOnly(string path, bool isDirectory)
        {
            try
            {
                if (isDirectory)
                {
                    if (Directory.Exists(path))
                    {
                        foreach (var file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                        {
                            var a = File.GetAttributes(file);
                            if (a.HasFlag(FileAttributes.ReadOnly))
                            {
                                File.SetAttributes(file, a & ~FileAttributes.ReadOnly);
                            }
                        }
                    }
                }
                else if (File.Exists(path))
                {
                    var a = File.GetAttributes(path);
                    if (a.HasFlag(FileAttributes.ReadOnly))
                    {
                        File.SetAttributes(path, a & ~FileAttributes.ReadOnly);
                    }
                }
            }
            catch { }
        }

        public static bool TryDeleteFileSystemItem(string path, bool isDirectory, out string? errorMessage)
        {
            return SafeIO(() =>
            {
                ClearReadOnly(path, isDirectory);

                if (isDirectory)
                {
                    if (Directory.Exists(path))
                    {
                        Directory.Delete(path, true);
                    }
                }
                else
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }
            }, "Delete", path, out errorMessage);
        }

        public static bool TryCopyFile(string source, string dest, bool overwrite, out string? errorMessage)
        {
            if (string.Equals(source, dest, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "Source and destination are identical.";
                return false;
            }

            return SafeIO(() =>
            {
                string? dir = Path.GetDirectoryName(dest);
                if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                if (overwrite)
                {
                    ClearReadOnly(dest, false);
                }

                File.Copy(source, dest, overwrite);
            }, "Copy", dest, out errorMessage);
        }

        public static bool TryMoveFileSystemItem(string source, string dest, bool isDirectory, out string? errorMessage)
        {
            if (string.Equals(source, dest, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = "Source and destination are identical.";
                return false;
            }

            return SafeIO(() =>
            {
                if (isDirectory)
                {
                    if (dest.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException("Cannot move a folder into itself.");
                    }

                    try
                    {
                        Directory.Move(source, dest);
                    }
                    catch (IOException)
                    {
                        CopyDirectory(source, dest);
                        TryDeleteFileSystemItem(source, true, out _);
                    }
                }
                else
                {
                    ClearReadOnly(dest, false);
                    try
                    {
                        File.Move(source, dest);
                    }
                    catch (IOException)
                    {
                        File.Copy(source, dest, true);
                        TryDeleteFileSystemItem(source, false, out _);
                    }
                }
            }, "Move", source, out errorMessage);
        }

        public static bool TryCreateDirectory(string path, out string? errorMessage)
        {
            return SafeIO(() =>
            {
                if (!Directory.Exists(path))
                {
                    Directory.CreateDirectory(path);
                }
            }, "Create folder", path, out errorMessage);
        }
    }
}
