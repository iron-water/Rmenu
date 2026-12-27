using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Rmemu.Methods
{
    static class AppConfig
    {
        static AppConfig()
        {
            CreateDirectory();
            ReloadConfig();
            LoadLanguage();
        }

        public const string GithubRepo = "https://github.com/iron-water/Rmenu";
        public const string GithubLatest = "https://github.com/iron-water/Rmenu/releases/latest";
        public const string GithubLatestApi = "https://api.github.com/repos/iron-water/Rmenu/releases/latest";
        public const string GithubLangsApi = "https://api.github.com/repos/iron-water/Rmenu/contents/languages";
        public const string GithubLangsRawDir = "https://raw.githubusercontent.com/iron-water/Rmenu/master/languages";
        public const string GithubTexts = "https://raw.githubusercontent.com/iron-water/Rmenu/master/Rmemu/Properties/Resources/Texts";

        public static readonly string AppConfigDir = Path.Combine(AppContext.BaseDirectory, "Config");
        public static readonly string AppDataDir = Environment.ExpandEnvironmentVariables(@"%AppData%\Rmemu");
        public static readonly string AppDataConfigDir = $@"{AppDataDir}\Config";
        public static readonly string ConfigDir = SelectConfigDirectory(AppConfigDir, AppDataConfigDir);
        public static readonly bool SaveToAppDir = ConfigDir == AppConfigDir;
        public static readonly bool IsFirstRun = !Directory.Exists(ConfigDir);
        public static string ConfigIni = $@"{ConfigDir}\Config.ini";
        public static string BackupDir = $@"{ConfigDir}\Backup";
        public static string LangsDir = $@"{ConfigDir}\Languages";
        public static string ProgramsDir = $@"{ConfigDir}\Programs";
        public static string DicsDir = $@"{ConfigDir}\Dictionaries";
        public static string WebDicsDir = $@"{DicsDir}\Web";
        public static string UserDicsDir = $@"{DicsDir}\User";

        public static string WebGuidInfosDic = $@"{WebDicsDir}\{GUIDINFOSDICINI}";
        public static string WebDetailedEditDic = $@"{WebDicsDir}\{DETAILEDEDITDICXML}";
        public static string WebEnhanceMenusDic = $@"{WebDicsDir}\{ENHANCEMENUSICXML}";
        public static string WebUwpModeItemsDic = $@"{WebDicsDir}\{UWPMODEITEMSDICXML}";

        public static string UserGuidInfosDic = $@"{UserDicsDir}\{GUIDINFOSDICINI}";
        public static string UserDetailedEditDic = $@"{UserDicsDir}\{DETAILEDEDITDICXML}";
        public static string UserEnhanceMenusDic = $@"{UserDicsDir}\{ENHANCEMENUSICXML}";
        public static string UserUwpModeItemsDic = $@"{UserDicsDir}\{UWPMODEITEMSDICXML}";

        public const string ZH_CNINI = "zh-CN.ini";
        public const string GUIDINFOSDICINI = "GuidInfosDic.ini";
        public const string DETAILEDEDITDICXML = "DetailedEditDic.xml";
        public const string ENHANCEMENUSICXML = "EnhanceMenusDic.xml";
        public const string UWPMODEITEMSDICXML = "UwpModeItemsDic.xml";

        public static readonly Dictionary<string, string> EngineUrlsDic = new Dictionary<string, string>
        {
            { "Bing", "https://www.bing.com/search?q=%s" },
            { "Baidu", "https://www.baidu.com/s?wd=%s" },
            { "Google", "https://www.google.com/search?q=%s" },
            { "Yandex", "https://yandex.com/search/?text=%s" },
            { "DuckDuckGo", "https://duckduckgo.com/?q=%s" },
            { "Sogou", "https://www.sogou.com/web?query=%s" },
            { "360", "https://www.so.com/s?q=%s" },
        };

        private static readonly object ConfigGate = new object();
        private static readonly IniReader ConfigReader = new IniReader(ConfigIni);
        private static readonly IniWriter ConfigWriter = new IniWriter(ConfigIni);

        private static string GetGeneralValue(string key)
        {
            lock(ConfigGate) return ConfigReader.GetValue("General", key);
        }

        private static void SetGeneralValue(string key, object value)
        {
            lock(ConfigGate)
            {
                ConfigWriter.SetValue("General", key, value);
                ReloadConfig();
            }
        }

        private static string GetWindowValue(string key)
        {
            lock(ConfigGate) return ConfigReader.GetValue("Window", key);
        }

        private static void SetWindowValue(string key, object value)
        {
            lock(ConfigGate)
            {
                ConfigWriter.SetValue("Window", key, value);
                ReloadConfig();
            }
        }

        public static void ReloadConfig()
        {
            lock(ConfigGate) ConfigReader.LoadFile(ConfigIni);
        }

        internal static string SelectConfigDirectory(string portable, string roaming)
        {
            if(!Directory.Exists(portable)) return roaming;
            try
            {
                string probe = Path.Combine(portable, ".write-" + Guid.NewGuid().ToString("N"));
                using(var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
                return portable;
            }
            catch(Exception ex) when(ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                return roaming;
            }
        }

        private static void CreateDirectory()
        {
            foreach(string dirPath in new[] { ConfigDir, ProgramsDir, BackupDir, LangsDir, DicsDir, WebDicsDir, UserDicsDir })
            {
                Directory.CreateDirectory(dirPath);
                //根配置目录本身不删：IsFirstRun 与语言引导都靠它是否存在。
                if(dirPath == ConfigDir) continue;
                AppDomain.CurrentDomain.ProcessExit += (sender, e) =>
                {
                    try
                    {
                        if(Directory.Exists(dirPath) && Directory.GetFileSystemEntries(dirPath).Length == 0) Directory.Delete(dirPath);
                    }
                    catch(IOException) { /* Another operation may still be using the directory. */ }
                    catch(UnauthorizedAccessException) { /* Cleanup must not prevent application exit. */ }
                };
            }
        }

        private static void LoadLanguage()
        {
            language = GetGeneralValue("Language");
            if(string.Equals(language, "default", StringComparison.OrdinalIgnoreCase))
            {
                LanguageIniPath = "";
                return;
            }
            if(language == "") language = CultureInfo.CurrentUICulture.Name;
            if(TryLanguageFile(language + ".ini", out string path) && File.Exists(path))
            {
                LanguageIniPath = path;
            }
            else
            {
                //语言文件暂时缺失时只回退到内建词典，不改写用户的配置选择。
                LanguageIniPath = "";
                language = "";
            }
        }

        // Configuration, installed files and the remote listing must resolve to the same directory.
        internal static bool TryLanguageFile(string name, out string path)
        {
            path = null;
            if(string.IsNullOrWhiteSpace(name) || !name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)) return false;
            string code = Path.GetFileNameWithoutExtension(name);
            return code.Trim() == code && DictionarySafety.IsSafeKeyName(code)
                && !code.Equals("default", StringComparison.OrdinalIgnoreCase)
                && DictionarySafety.TryResolveContainedFile(LangsDir, name, out path);
        }

        public static string LanguageIniPath { get; private set; }

        private static string language;
        public static string Language
        {
            get => language;
            set => SetGeneralValue("Language", value);
        }

        public static bool AutoBackup
        {
            get => GetGeneralValue("AutoBackup") != "0";
            set => SetGeneralValue("AutoBackup", value ? 1 : 0);
        }

        public static DateTime LastCheckUpdateTime
        {
            get
            {
                // 未记录或损坏的时间戳都不应阻止下次检查。
                if(!long.TryParse(GetGeneralValue("LastCheckUpdateTime"), out long time)) return DateTime.MinValue;
                try { return DateTime.FromBinary(time); }
                catch(ArgumentException) { return DateTime.MinValue; }
            }
            set
            {
                SetGeneralValue("LastCheckUpdateTime", value.ToBinary());
                if(LastCheckUpdateTime != value) throw new IOException($"{ConfigIni} (LastCheckUpdateTime)");
            }
        }

        public static bool ProtectOpenItem
        {
            get => GetGeneralValue("ProtectOpenItem") != "0";
            set => SetGeneralValue("ProtectOpenItem", value ? 1 : 0);
        }

        public static string EngineUrl
        {
            get
            {
                string url = GetGeneralValue("EngineUrl");
                if(string.IsNullOrEmpty(url)) url = EngineUrlsDic.Values.ToArray()[0];
                return url;
            }
            set => SetGeneralValue("EngineUrl", value);
        }

        public static bool ShowFilePath
        {
            get => GetGeneralValue("ShowFilePath") == "1";
            set => SetGeneralValue("ShowFilePath", value ? 1 : 0);
        }

        /// <summary>是否在导航里展示高级工具（增强菜单/详细编辑/规则/屏蔽列表/IE）。默认关，面向普通用户。</summary>
        public static bool ShowAdvancedTools
        {
            get => GetGeneralValue("ShowAdvancedTools") == "1";
            set => SetGeneralValue("ShowAdvancedTools", value ? 1 : 0);
        }

        /// <summary>守护：自动监视右键菜单改动（默认开）。</summary>
        public static bool GuardAutoWatch
        {
            get => GetGeneralValue("GuardAutoWatch") != "0";
            set => SetGeneralValue("GuardAutoWatch", value ? 1 : 0);
        }

        /// <summary>守护：发现改动时自动还原（默认关，只提醒）。</summary>
        public static bool GuardAutoRestore
        {
            get => GetGeneralValue("GuardAutoRestore") == "1";
            set => SetGeneralValue("GuardAutoRestore", value ? 1 : 0);
        }

        public static bool WinXSortable
        {
            get => GetGeneralValue("WinXSortable") == "1";
            set => SetGeneralValue("WinXSortable", value ? 1 : 0);
        }

        public static bool OpenMoreRegedit
        {
            get => GetGeneralValue("OpenMoreRegedit") == "1";
            set => SetGeneralValue("OpenMoreRegedit", value ? 1 : 0);
        }

        public static bool OpenMoreExplorer
        {
            get => GetGeneralValue("OpenMoreExplorer") == "1";
            set => SetGeneralValue("OpenMoreExplorer", value ? 1 : 0);
        }

        public static bool HideDisabledItems
        {
            get => GetGeneralValue("HideDisabledItems") == "1";
            set => SetGeneralValue("HideDisabledItems", value ? 1 : 0);
        }

        public static bool HideSysStoreItems
        {
            get => GetGeneralValue("HideSysStoreItems") != "0";
            set => SetGeneralValue("HideSysStoreItems", value ? 1 : 0);
        }

        public static int UpdateFrequency
        {
            get
            {
                string value = GetGeneralValue("UpdateFrequency");
                if(int.TryParse(value, out int day))
                {
                    if(day == -1 || day == 7 || day == 90) return day;
                }
                return 30;
            }
            set => SetGeneralValue("UpdateFrequency", value);
        }

        public static bool TopMost
        {
            get => GetWindowValue("TopMost") == "1";
            set => SetWindowValue("TopMost", value ? 1 : 0);
        }

        public static Size MainFormSize
        {
            get
            {
                string str = GetWindowValue("MainFormSize");
                int index = str.IndexOf(',');
                if(index == -1) return Size.Empty;
                if(int.TryParse(str.Substring(0, index), out int x))
                    if(int.TryParse(str.Substring(index + 1), out int y))
                        return x > 0 && y > 0 ? new Size(x, y) : Size.Empty;
                return Size.Empty;
            }
            set => SetWindowValue("MainFormSize", value.Width + "," + value.Height);
        }
    }
}