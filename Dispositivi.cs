// Accesso alle cartelle di telefoni e fotocamere collegati via USB (MTP), che Windows
// mostra in "Questo PC" senza lettera di unità. Usa le API della Shell di Windows
// (IShellItem, IFileOperation, IFileOpenDialog). .NET Framework 4.x, C# 5.
//
// Una cartella di un dispositivo si indica con lo stesso percorso che compare nella barra
// degli indirizzi di Esplora file, per esempio:
//     Questo PC\Galaxy S21\Memoria interna condivisa\DCIM\Camera
// Le cartelle normali restano percorsi classici (C:\Foto, \\server\condivisa).

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Threading;
using System.Windows.Forms;

namespace TrovaDuplicati
{
    // ------------------------------------------------------------------
    // Dichiarazioni COM della Shell
    // ------------------------------------------------------------------
    enum SIGDN : uint
    {
        NORMALDISPLAY = 0x00000000,
        PARENTRELATIVEEDITING = 0x80031001,
        DESKTOPABSOLUTEPARSING = 0x80028000,
        FILESYSPATH = 0x80058000,
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct PROPERTYKEY
    {
        public Guid fmtid;
        public uint pid;
        public PROPERTYKEY(string guid, uint id) { fmtid = new Guid(guid); pid = id; }
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid bhid,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(SIGDN sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem2
    {
        // IShellItem
        void BindToHandler(IntPtr pbc, [MarshalAs(UnmanagedType.LPStruct)] Guid bhid,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(SIGDN sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
        // IShellItem2
        void GetPropertyStore(int flags, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);
        void GetPropertyStoreWithCreateObject(int flags, IntPtr punkCreateObject, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);
        void GetPropertyStoreForKeys(IntPtr rgKeys, uint cKeys, int flags, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);
        void GetPropertyDescriptionList(ref PROPERTYKEY keyType, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, out IntPtr ppv);
        void Update(IntPtr pbc);
        void GetProperty(ref PROPERTYKEY key, IntPtr ppropvar);
        void GetCLSID(ref PROPERTYKEY key, out Guid pclsid);
        [PreserveSig] int GetFileTime(ref PROPERTYKEY key, out System.Runtime.InteropServices.ComTypes.FILETIME pft);
        [PreserveSig] int GetInt32(ref PROPERTYKEY key, out int pi);
        [PreserveSig] int GetString(ref PROPERTYKEY key, [MarshalAs(UnmanagedType.LPWStr)] out string ppsz);
        [PreserveSig] int GetUInt32(ref PROPERTYKEY key, out uint pui);
        [PreserveSig] int GetUInt64(ref PROPERTYKEY key, out ulong pull);
        [PreserveSig] int GetBool(ref PROPERTYKEY key, out int pf);
    }

    [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumShellItems
    {
        [PreserveSig] int Next(uint celt, [MarshalAs(UnmanagedType.Interface)] out IShellItem rgelt, out uint pceltFetched);
        void Skip(uint celt);
        void Reset();
        void Clone(out IEnumShellItems ppenum);
    }

    [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(IntPtr pfops, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOperationFlags(uint dwOperationFlags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string pszMessage);
        void SetProgressDialog(IntPtr popd);
        void SetProperties(IntPtr pproparray);
        void SetOwnerWindow(IntPtr hwndOwner);
        void ApplyPropertiesToItem(IShellItem psiItem);
        void ApplyPropertiesToItems(IntPtr punkItems);
        void RenameItem(IShellItem psiItem, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
        void RenameItems(IntPtr pUnkItems, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName);
        void MoveItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszNewName, IntPtr pfopsItem);
        void MoveItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        void CopyItem(IShellItem psiItem, IShellItem psiDestinationFolder, [MarshalAs(UnmanagedType.LPWStr)] string pszCopyName, IntPtr pfopsItem);
        void CopyItems(IntPtr punkItems, IShellItem psiDestinationFolder);
        void DeleteItem(IShellItem psiItem, IntPtr pfopsItem);
        void DeleteItems(IntPtr punkItems);
        void NewItem(IShellItem psiDestinationFolder, uint dwFileAttributes, [MarshalAs(UnmanagedType.LPWStr)] string pszName,
            [MarshalAs(UnmanagedType.LPWStr)] string pszTemplateName, IntPtr pfopsItem);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool pfAnyOperationsAborted);
    }

    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr parent); // IModalWindow
        void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
        void SetFileTypeIndex(uint iFileType);
        void GetFileTypeIndex(out uint piFileType);
        void Advise(IntPtr pfde, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOptions(uint fos);
        void GetOptions(out uint pfos);
        void SetDefaultFolder(IShellItem psi);
        void SetFolder(IShellItem psi);
        void GetFolder(out IShellItem ppsi);
        void GetCurrentSelection(out IShellItem ppsi);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void GetResult(out IShellItem ppsi);
        void AddPlace(IShellItem psi, int fdap);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close(int hr);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(IntPtr pFilter);
    }

    static class ShellNative
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        public static extern void SHCreateItemFromParsingName(string pszPath, IntPtr pbc,
            [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem ppv);

        public static readonly Guid IID_IShellItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");
        public static readonly Guid IID_IEnumShellItems = new Guid("70629033-e363-4a28-a567-0db78006e6d7");
        public static readonly Guid BHID_EnumItems = new Guid("94f60519-2850-4924-aa5a-d15e84868039");
        public static readonly Guid CLSID_FileOperation = new Guid("3ad05575-8857-4850-9277-11b85bdb8e09");
        public static readonly Guid CLSID_FileOpenDialog = new Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7");
        public const string ComputerParsingName = "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}";

        public static PROPERTYKEY PKEY_Size = new PROPERTYKEY("B725F130-47EF-101A-A5F1-02608C9EEBAC", 12);
        public static PROPERTYKEY PKEY_DateModified = new PROPERTYKEY("B725F130-47EF-101A-A5F1-02608C9EEBAC", 14);
        public static PROPERTYKEY PKEY_FileName = new PROPERTYKEY("41CF5AE0-F75A-4806-BD87-59C7D9248EB9", 100);

        public const uint SFGAO_STREAM = 0x00400000;
        public const uint SFGAO_FOLDER = 0x20000000;

        public const uint FOF_SILENT = 0x0004;
        public const uint FOF_NOCONFIRMATION = 0x0010;
        public const uint FOF_NOCONFIRMMKDIR = 0x0200;
        public const uint FOF_NOERRORUI = 0x0400;
        public const uint FOFX_EARLYFAILURE = 0x00100000;

        public const uint FOS_NOCHANGEDIR = 0x8;
        public const uint FOS_PICKFOLDERS = 0x20;
        public const uint FOS_ALLNONSTORAGEITEMS = 0x80;
        public const uint FOS_PATHMUSTEXIST = 0x800;
        public const int ERROR_CANCELLED_HR = unchecked((int)0x800704C7);
    }

    // ------------------------------------------------------------------
    // Operazioni su cartelle di dispositivi (telefoni ecc.)
    // Tutti i metodi vanno chiamati da un thread STA.
    // ------------------------------------------------------------------
    static class DeviceFs
    {
        // true se il percorso indica una cartella di "Questo PC" senza lettera di unità
        public static bool IsDevicePath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return false;
            path = path.Trim();
            if (path.Length >= 2 && path[1] == ':') return false;           // C:\...
            if (path.StartsWith("\\") || path.StartsWith("/")) return false; // \\server\... o relativo
            return path.IndexOf('\\') > 0;
        }

        static string[] Segments(string path)
        {
            return path.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToArray();
        }

        public static string NormalizeDevicePath(string path)
        {
            return string.Join("\\", Segments(path));
        }

        // Nome del dispositivo (secondo elemento del percorso), es. "Galaxy S21"
        public static string DeviceName(string path)
        {
            string[] s = Segments(path);
            return s.Length > 1 ? s[1] : path;
        }

        public static IShellItem Computer()
        {
            IShellItem it;
            ShellNative.SHCreateItemFromParsingName(ShellNative.ComputerParsingName, IntPtr.Zero, ShellNative.IID_IShellItem, out it);
            return it;
        }

        public static string DisplayName(IShellItem it)
        {
            try { string s; it.GetDisplayName(SIGDN.NORMALDISPLAY, out s); return s ?? ""; }
            catch { return ""; }
        }

        // Nome reale del file (con estensione, anche se Esplora file la nasconde)
        public static string FileName(IShellItem it)
        {
            IShellItem2 it2 = it as IShellItem2;
            if (it2 != null)
            {
                try
                {
                    string s;
                    if (it2.GetString(ref ShellNative.PKEY_FileName, out s) == 0 && !string.IsNullOrEmpty(s)) return s;
                }
                catch { }
            }
            try
            {
                string s;
                it.GetDisplayName(SIGDN.PARENTRELATIVEEDITING, out s);
                if (!string.IsNullOrEmpty(s)) return s;
            }
            catch { }
            return DisplayName(it);
        }

        public static bool IsFolder(IShellItem it)
        {
            uint attr;
            if (it.GetAttributes(ShellNative.SFGAO_FOLDER | ShellNative.SFGAO_STREAM, out attr) < 0) return false;
            return (attr & ShellNative.SFGAO_FOLDER) != 0 && (attr & ShellNative.SFGAO_STREAM) == 0;
        }

        public static long Size(IShellItem it)
        {
            IShellItem2 it2 = it as IShellItem2;
            ulong v;
            if (it2 != null)
            {
                try { if (it2.GetUInt64(ref ShellNative.PKEY_Size, out v) == 0) return (long)v; } catch { }
            }
            return -1;
        }

        public static DateTime ModifiedUtc(IShellItem it)
        {
            IShellItem2 it2 = it as IShellItem2;
            if (it2 != null)
            {
                try
                {
                    System.Runtime.InteropServices.ComTypes.FILETIME ft;
                    if (it2.GetFileTime(ref ShellNative.PKEY_DateModified, out ft) == 0)
                    {
                        long t = ((long)(uint)ft.dwHighDateTime << 32) | (uint)ft.dwLowDateTime;
                        if (t > 0) return DateTime.FromFileTimeUtc(t);
                    }
                }
                catch { }
            }
            return DateTime.MinValue;
        }

        public static List<IShellItem> Children(IShellItem folder)
        {
            List<IShellItem> list = new List<IShellItem>();
            object o;
            folder.BindToHandler(IntPtr.Zero, ShellNative.BHID_EnumItems, ShellNative.IID_IEnumShellItems, out o);
            IEnumShellItems en = (IEnumShellItems)o;
            while (true)
            {
                IShellItem child;
                uint fetched;
                int hr = en.Next(1, out child, out fetched);
                if (hr != 0 || fetched == 0 || child == null) break;
                list.Add(child);
            }
            return list;
        }

        static bool NameMatches(IShellItem it, string name)
        {
            return string.Equals(DisplayName(it), name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(FileName(it), name, StringComparison.OrdinalIgnoreCase);
        }

        public static IShellItem FindChild(IShellItem folder, string name)
        {
            List<IShellItem> kids = Children(folder);
            // Prima corrispondenza esatta, poi senza distinzione maiuscole/minuscole
            foreach (IShellItem k in kids)
                if (DisplayName(k) == name || FileName(k) == name) return k;
            foreach (IShellItem k in kids)
                if (NameMatches(k, name)) return k;
            return null;
        }

        // Trova la cartella del dispositivo. Restituisce null se il telefono non è collegato
        // o il percorso non esiste.
        public static IShellItem Resolve(string path)
        {
            string[] seg = Segments(path);
            if (seg.Length < 2) return null;
            IShellItem cur = Computer();
            for (int i = 1; i < seg.Length; i++)
            {
                cur = FindChild(cur, seg[i]);
                if (cur == null) return null;
            }
            return cur;
        }

        // Percorso (locale o "Questo PC\...") di un elemento scelto nella finestra di selezione
        public static string PathOf(IShellItem it, out string error)
        {
            error = null;
            try
            {
                string fs;
                it.GetDisplayName(SIGDN.FILESYSPATH, out fs);
                if (!string.IsNullOrEmpty(fs)) return fs;
            }
            catch { }

            List<string> names = new List<string>();
            IShellItem cur = it;
            while (true)
            {
                string parsing = "";
                try { cur.GetDisplayName(SIGDN.DESKTOPABSOLUTEPARSING, out parsing); } catch { }
                if (string.Equals(parsing, ShellNative.ComputerParsingName, StringComparison.OrdinalIgnoreCase))
                {
                    if (names.Count == 0) break;
                    names.Add(DisplayName(cur));
                    names.Reverse();
                    return string.Join("\\", names);
                }
                names.Add(DisplayName(cur));
                IShellItem parent = null;
                try { cur.GetParent(out parent); } catch { }
                if (parent == null) break;
                cur = parent;
            }
            error = "Scegli una cartella del PC oppure una cartella di un telefono o dispositivo collegato (in \"Questo PC\").";
            return null;
        }

        public static string NotFoundMessage(string path)
        {
            return "Dispositivo o cartella non trovati:\n" + path +
                "\n\nCollega il telefono con il cavo USB, sbloccalo e scegli \"Trasferimento file\" " +
                "(su iPhone tocca \"Consenti\"). Poi riprova.";
        }

        // Crea (se manca) la sottocartella "name" dentro "parent" e la restituisce
        public static IShellItem EnsureSubfolder(IShellItem parent, string name)
        {
            IShellItem existing = FindChild(parent, name);
            if (existing != null) return existing;
            IFileOperation op = NewOperation();
            try
            {
                op.NewItem(parent, 0x10 /* FILE_ATTRIBUTE_DIRECTORY */, name, null, IntPtr.Zero);
                op.PerformOperations();
            }
            finally { Marshal.ReleaseComObject(op); }
            existing = FindChild(parent, name);
            if (existing == null) throw new IOException("impossibile creare la cartella \"" + name + "\" sul dispositivo");
            return existing;
        }

        static IFileOperation NewOperation()
        {
            IFileOperation op = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(ShellNative.CLSID_FileOperation));
            op.SetOperationFlags(ShellNative.FOF_SILENT | ShellNative.FOF_NOCONFIRMATION | ShellNative.FOF_NOCONFIRMMKDIR |
                                 ShellNative.FOF_NOERRORUI | ShellNative.FOFX_EARLYFAILURE);
            return op;
        }

        public static IShellItem ItemFromLocalPath(string path)
        {
            IShellItem it;
            ShellNative.SHCreateItemFromParsingName(path, IntPtr.Zero, ShellNative.IID_IShellItem, out it);
            return it;
        }

        // Copia un file (da/verso dispositivo o PC) nella cartella indicata, sostituendo
        // un eventuale file con lo stesso nome.
        public static void CopyFile(IShellItem source, IShellItem destFolder, string name)
        {
            IFileOperation op = NewOperation();
            try
            {
                op.CopyItem(source, destFolder, name, IntPtr.Zero);
                op.PerformOperations();
                bool aborted;
                op.GetAnyOperationsAborted(out aborted);
                if (aborted) throw new IOException("copia interrotta");
            }
            finally { Marshal.ReleaseComObject(op); }
        }

        // Esegue "work" in un thread STA (necessario per la Shell) e ne attende la fine.
        public static void RunSta(Action work)
        {
            Exception error = null;
            Thread t = new Thread(delegate()
            {
                try { work(); }
                catch (Exception ex) { error = ex; }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
            t.Join();
            if (error != null) throw new TargetInvocationWrapper(error);
        }

        class TargetInvocationWrapper : Exception
        {
            public TargetInvocationWrapper(Exception inner) : base(inner.Message, inner) { }
        }

        // Finestra di Windows per scegliere una cartella, anche su un telefono collegato.
        // Restituisce il percorso scelto oppure null se annullato.
        public static string BrowseFolder(IWin32Window owner, string title, string initial)
        {
            IFileDialog dlg = (IFileDialog)Activator.CreateInstance(Type.GetTypeFromCLSID(ShellNative.CLSID_FileOpenDialog));
            try
            {
                dlg.SetOptions(ShellNative.FOS_PICKFOLDERS | ShellNative.FOS_ALLNONSTORAGEITEMS |
                               ShellNative.FOS_NOCHANGEDIR | ShellNative.FOS_PATHMUSTEXIST);
                dlg.SetTitle(title);
                try
                {
                    IShellItem start = null;
                    if (!string.IsNullOrWhiteSpace(initial))
                    {
                        if (IsDevicePath(initial)) start = Resolve(initial);
                        else if (Directory.Exists(initial)) start = ItemFromLocalPath(initial);
                    }
                    if (start != null) dlg.SetFolder(start);
                }
                catch { }

                while (true)
                {
                    int hr = dlg.Show(owner != null ? owner.Handle : IntPtr.Zero);
                    if (hr == ShellNative.ERROR_CANCELLED_HR) return null;
                    if (hr != 0) Marshal.ThrowExceptionForHR(hr);
                    IShellItem result;
                    dlg.GetResult(out result);
                    string error;
                    string path = PathOf(result, out error);
                    if (path != null) return path;
                    MessageBox.Show(owner, error, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            finally { Marshal.ReleaseComObject(dlg); }
        }
    }

    // ------------------------------------------------------------------
    // Elenco dei file di una cartella (del PC o di un dispositivo), con percorsi relativi
    // ------------------------------------------------------------------
    class FileEntry
    {
        public string Rel;                      // percorso relativo, es. "2024\IMG_001.jpg"
        public long Size;
        public DateTime ModifiedUtc;            // DateTime.MinValue se sconosciuta
        public string LocalPath;                // file del PC
        public IShellItem Item;                 // file del dispositivo
    }

    class FolderListing
    {
        public string Path;
        public bool IsDevice;
        public bool Exists;
        public string LocalRoot;                // cartella del PC (con "\" finale)
        public IShellItem RootItem;             // cartella del dispositivo
        public Dictionary<string, FileEntry> Files = new Dictionary<string, FileEntry>(StringComparer.OrdinalIgnoreCase);
        // Cartelle del dispositivo già trovate, per percorso relativo ("" = cartella principale)
        public Dictionary<string, IShellItem> DeviceFolders = new Dictionary<string, IShellItem>(StringComparer.OrdinalIgnoreCase);

        // Va chiamato da un thread STA. "progress" riceve il numero di file trovati finora.
        public static FolderListing Read(string path, BackgroundWorker worker, List<string> errors, Action<int> progress)
        {
            FolderListing l = new FolderListing();
            l.Path = path;
            l.IsDevice = DeviceFs.IsDevicePath(path);
            if (l.IsDevice)
            {
                l.RootItem = DeviceFs.Resolve(path);
                l.Exists = l.RootItem != null;
                if (l.Exists)
                {
                    l.DeviceFolders[""] = l.RootItem;
                    l.ReadDevice(l.RootItem, "", worker, errors, progress);
                }
            }
            else
            {
                string root = path.TrimEnd('\\');
                if (root.EndsWith(":")) root += "\\";
                l.Exists = Directory.Exists(root);
                l.LocalRoot = System.IO.Path.GetFullPath(root).TrimEnd('\\') + "\\";
                if (l.Exists) l.ReadLocal(root, worker, errors, progress);
            }
            return l;
        }

        void ReadDevice(IShellItem folder, string rel, BackgroundWorker worker, List<string> errors, Action<int> progress)
        {
            if (worker != null && worker.CancellationPending) return;
            List<IShellItem> kids;
            try { kids = DeviceFs.Children(folder); }
            catch (Exception ex)
            {
                errors.Add((rel.Length == 0 ? Path : Path + "\\" + rel) + " (" + ex.Message + ")");
                return;
            }
            List<KeyValuePair<string, IShellItem>> subfolders = new List<KeyValuePair<string, IShellItem>>();
            foreach (IShellItem k in kids)
            {
                string name = DeviceFs.FileName(k);
                if (string.IsNullOrEmpty(name)) continue;
                string childRel = rel.Length == 0 ? name : rel + "\\" + name;
                if (DeviceFs.IsFolder(k))
                {
                    subfolders.Add(new KeyValuePair<string, IShellItem>(childRel, k));
                    continue;
                }
                FileEntry fe = new FileEntry();
                fe.Rel = childRel;
                fe.Size = DeviceFs.Size(k);
                fe.ModifiedUtc = DeviceFs.ModifiedUtc(k);
                fe.Item = k;
                Files[childRel] = fe;
                if (progress != null) progress(Files.Count);
            }
            foreach (KeyValuePair<string, IShellItem> sf in subfolders)
            {
                DeviceFolders[sf.Key] = sf.Value;
                ReadDevice(sf.Value, sf.Key, worker, errors, progress);
                if (worker != null && worker.CancellationPending) return;
            }
        }

        void ReadLocal(string dir, BackgroundWorker worker, List<string> errors, Action<int> progress)
        {
            if (worker != null && worker.CancellationPending) return;
            try
            {
                foreach (string f in Directory.GetFiles(dir))
                {
                    FileInfo fi = new FileInfo(f);
                    string full = fi.FullName;
                    if (!full.StartsWith(LocalRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    FileEntry fe = new FileEntry();
                    fe.Rel = full.Substring(LocalRoot.Length);
                    fe.Size = fi.Length;
                    fe.ModifiedUtc = fi.LastWriteTimeUtc;
                    fe.LocalPath = full;
                    Files[fe.Rel] = fe;
                }
                if (progress != null) progress(Files.Count);
            }
            catch (Exception ex)
            {
                errors.Add(dir + " (" + ex.Message + ")");
            }
            string[] subdirs;
            try { subdirs = Directory.GetDirectories(dir); }
            catch { return; }
            foreach (string d in subdirs)
            {
                try
                {
                    FileAttributes attr = File.GetAttributes(d);
                    if ((attr & FileAttributes.ReparsePoint) != 0) continue; // evita link/giunzioni
                    if ((attr & FileAttributes.System) != 0 && (attr & FileAttributes.Hidden) != 0) continue; // es. $RECYCLE.BIN
                }
                catch { continue; }
                ReadLocal(d, worker, errors, progress);
                if (worker != null && worker.CancellationPending) return;
            }
        }

        // Cartella del dispositivo per il percorso relativo indicato, creandola se manca
        public IShellItem EnsureDeviceFolder(string relDir)
        {
            IShellItem it;
            if (DeviceFolders.TryGetValue(relDir, out it)) return it;
            int cut = relDir.LastIndexOf('\\');
            string parentRel = cut < 0 ? "" : relDir.Substring(0, cut);
            string name = cut < 0 ? relDir : relDir.Substring(cut + 1);
            IShellItem parent = EnsureDeviceFolder(parentRel);
            it = DeviceFs.EnsureSubfolder(parent, name);
            DeviceFolders[relDir] = it;
            return it;
        }
    }

    // Regola comune a backup e confronto per dire se due file sono uguali
    static class FileCompare
    {
        // Se è coinvolto un telefono, la data di modifica spesso non viene conservata dalla copia:
        // in quel caso basta che nome e dimensione coincidano.
        public static bool Same(FileEntry a, FileEntry b, bool deviceInvolved)
        {
            if (a.Size < 0 || b.Size < 0 || a.Size != b.Size) return false;
            if (deviceInvolved) return true;
            return Math.Abs((a.ModifiedUtc - b.ModifiedUtc).TotalSeconds) <= 2;
        }
    }
}
