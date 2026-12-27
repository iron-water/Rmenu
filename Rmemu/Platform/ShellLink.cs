using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace Rmemu.Platform
{
    public class ShellLink : IDisposable
    {
        [ComImport]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        [Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
            void GetIDList(out IntPtr ppidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
            void GetHotKey(out ushort pwHotkey);
            void SetHotKey(ushort wHotKey);
            void GetShowCmd(out int piShowCmd);
            void SetShowCmd(int iShowCmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
            void Resolve(IntPtr hwnd, uint fFlags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
        }

        [ComImport]
        [ClassInterface(ClassInterfaceType.None)]
        [Guid("00021401-0000-0000-C000-000000000046")]
        private class CShellLink { }

        [ComImport]
        [Guid("45e2b4ae-b1c3-11d0-b92f-00a0c90312e1")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkDataList
        {
            void AddDataBlock(IntPtr pDataBlock);
            void CopyDataBlock(uint dwSig, out IntPtr ppDataBlock);
            void RemoveDataBlock(uint dwSig);
            void GetFlags(out ShellLinkDataFlags pdwFlags);
            void SetFlags(ShellLinkDataFlags dwFlags);
        }

        [Flags]
        enum ShellLinkDataFlags : uint
        {
            Default = 0x00000000,
            HasIdList = 0x00000001,
            HasLinkInfo = 0x00000002,
            HasName = 0x00000004,
            HasRelpath = 0x00000008,
            HasWorkingdir = 0x00000010,
            HasArgs = 0x00000020,
            HasIconLocation = 0x00000040,
            Unicode = 0x00000080,
            ForceNoLinkInfo = 0x00000100,
            HasExpSz = 0x00000200,
            RunInSeparate = 0x00000400,
            HasLogo3Id = 0x00000800,
            HasDarwinId = 0x00001000,
            RunasUser = 0x00002000,
            HasExpIconSz = 0x00004000,
            NoPidlAlias = 0x00008000,
            ForceUncname = 0x00010000,
            RunWithShimlayer = 0x00020000,
            ForceNoLinktrack = 0x00040000,
            EnableTargetMetadata = 0x00080000,
            DisableLinkPathTracking = 0x00100000,
            DisableKnownfolderRelativeTracking = 0x00200000,
            NoKFAlias = 0x00400000,
            AllowLinkToLink = 0x00800000,
            UnaliasOnSave = 0x01000000,
            PreferEnvironmentPath = 0x02000000,
            KeepLocalIdListForUncTarget = 0x04000000,
            Valid = 0x07fff7ff,
            Reserved = 0x80000000
        }

        public enum WindowState { Normal, Minimized, Maximized }

        public struct ICONLOCATION
        {
            public string IconPath;
            public int IconIndex;
        }

        // Read saved text only. Do not ask Explorer to search for, resolve or inspect the target.
        private const int TextCapacity = 32768;
        private const uint SLGP_RAWPATH = 4;
        private const int STGM_READ = 0;

        private const int SW_SHOWMAXIMIZED = 3;
        private const int SW_SHOWMINIMIZED = 2;
        private const int SW_SHOWMINNOACTIVE = 7;
        private const int SW_SHOWNORMAL = 1;

        private IShellLinkW shellLinkW = null;
        private IPersistFile PersistFile => (IPersistFile)shellLinkW;
        private IShellLinkDataList LinkDataList => (IShellLinkDataList)shellLinkW;

        public string ShortcutPath { get; private set; }

        public string TargetPath
        {
            get
            {
                StringBuilder targetPath = new StringBuilder(TextCapacity);
                shellLinkW.GetPath(targetPath, targetPath.Capacity, IntPtr.Zero, SLGP_RAWPATH);
                return targetPath.ToString();
            }
            set
            {
                shellLinkW.SetPath(value);
            }
        }

        public string Arguments
        {
            get
            {
                StringBuilder arguments = new StringBuilder(TextCapacity);
                shellLinkW.GetArguments(arguments, arguments.Capacity);
                return arguments.ToString();
            }
            set
            {
                shellLinkW.SetArguments(value);
            }
        }

        public string WorkingDirectory
        {
            get
            {
                StringBuilder dirPath = new StringBuilder(TextCapacity);
                shellLinkW.GetWorkingDirectory(dirPath, dirPath.Capacity);
                return dirPath.ToString();
            }
            set
            {
                shellLinkW.SetWorkingDirectory(value);
            }
        }

        public ICONLOCATION IconLocation
        {
            get
            {
                StringBuilder iconPath = new StringBuilder(TextCapacity);
                shellLinkW.GetIconLocation(iconPath, iconPath.Capacity, out int iconIndex);
                return new ICONLOCATION { IconPath = iconPath.ToString(), IconIndex = iconIndex };
            }
            set
            {
                shellLinkW.SetIconLocation(value.IconPath, value.IconIndex);
            }
        }

        public string IconPath => IconLocation.IconPath;

        public int IconIndex => IconLocation.IconIndex;

        public string Description
        {
            get
            {
                StringBuilder description = new StringBuilder(TextCapacity);
                shellLinkW.GetDescription(description, description.Capacity);
                return description.ToString();
            }
            set
            {
                shellLinkW.SetDescription(value);
            }
        }

        // Preserve the packed key code and modifier bits without depending on a UI framework.
        public int HotKey
        {
            get
            {
                shellLinkW.GetHotKey(out ushort key);
                return ((key & 0xff00) << 8) | (key & 0xff);
            }
            set
            {
                if(value != 0 && ((value & 0xff0000) == 0 || (value & ~0xff00ff) != 0))
                    throw new ArgumentException("Hotkey must include a modifier key.");
                shellLinkW.SetHotKey((ushort)(((value & 0xff0000) >> 8) | (value & 0xff)));
            }
        }

        public WindowState WindowStyle
        {
            get
            {
                shellLinkW.GetShowCmd(out int style);
                return style switch
                {
                    SW_SHOWMINIMIZED or SW_SHOWMINNOACTIVE => WindowState.Minimized,
                    SW_SHOWMAXIMIZED => WindowState.Maximized,
                    _ => WindowState.Normal
                };
            }
            set => shellLinkW.SetShowCmd(value switch
            {
                WindowState.Minimized => SW_SHOWMINIMIZED,
                WindowState.Maximized => SW_SHOWMAXIMIZED,
                _ => SW_SHOWNORMAL
            });
        }

        public bool RunAsAdministrator
        {
            get
            {
                LinkDataList.GetFlags(out ShellLinkDataFlags flags);
                return (flags & ShellLinkDataFlags.RunasUser) == ShellLinkDataFlags.RunasUser;
            }
            set
            {
                LinkDataList.GetFlags(out ShellLinkDataFlags flags);
                if(value) flags |= ShellLinkDataFlags.RunasUser;
                else flags &= ~ShellLinkDataFlags.RunasUser;
                LinkDataList.SetFlags(flags);
            }
        }

        public ShellLink(string lnkPath = null)
        {
            shellLinkW = (IShellLinkW)new CShellLink();
            try
            {
                ShortcutPath = lnkPath;
                if(lnkPath != null && File.Exists(lnkPath)) Load(lnkPath);
            }
            catch { Dispose(); throw; }
        }

        ~ShellLink() { Dispose(false); }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected virtual void Dispose(bool disposing)
        {
            if(shellLinkW == null) return;
            Marshal.FinalReleaseComObject(shellLinkW);
            shellLinkW = null;
        }

        public void Save() { Save(this.ShortcutPath); }

        public void Save(string lnkPath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(lnkPath);
            PersistFile.Save(lnkPath, true);
            ShortcutPath = lnkPath;
        }

        public void Load() { Load(this.ShortcutPath); }

        public void Load(string lnkPath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(lnkPath);
            PersistFile.Load(lnkPath, STGM_READ);
            ShortcutPath = lnkPath;
        }

        // Editing a captured image keeps the original menu file closed throughout preview.
        [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPersistStream
        {
            void GetClassID(out Guid classId);
            [PreserveSig] int IsDirty();
            void Load(IStream source);
            void Save(IStream destination, [MarshalAs(UnmanagedType.Bool)] bool clearDirty);
            void GetSizeMax(out long size);
        }

        [DllImport("shlwapi.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Interface)]
        private static extern IStream SHCreateMemStream(byte[] initial, uint size);

        internal void LoadImage(byte[] bytes)
        {
            ArgumentNullException.ThrowIfNull(bytes);
            if(bytes.Length == 0) throw new InvalidDataException("快捷方式内容为空。");
            IStream stream = SHCreateMemStream(bytes, (uint)bytes.Length) ?? throw new OutOfMemoryException();
            try { ((IPersistStream)shellLinkW).Load(stream); }
            finally { Marshal.FinalReleaseComObject(stream); }
            ShortcutPath = null;
        }

        internal byte[] SaveImage()
        {
            IStream stream = SHCreateMemStream(null, 0) ?? throw new OutOfMemoryException();
            try
            {
                ((IPersistStream)shellLinkW).Save(stream, false);
                stream.Stat(out var info, 1);
                byte[] bytes = new byte[checked((int)info.cbSize)];
                stream.Seek(0, 0, IntPtr.Zero);
                IntPtr count = Marshal.AllocCoTaskMem(sizeof(int));
                try
                {
                    stream.Read(bytes, bytes.Length, count);
                    if(Marshal.ReadInt32(count) != bytes.Length) throw new EndOfStreamException();
                }
                finally { Marshal.FreeCoTaskMem(count); }
                return bytes;
            }
            finally { Marshal.FinalReleaseComObject(stream); }
        }
    }
}