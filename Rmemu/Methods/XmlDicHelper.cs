using Microsoft.Win32;
using System;
using System.Globalization;
using System.IO;
using System.Xml;

namespace Rmemu.Methods
{
    static class XmlDicHelper
    {
        public static bool JudgeOSVersion(XmlNode itemXN)
        {
            bool JudgeOne(XmlNode osXN)
            {
                //字典是外部数据：版本号写错时按“条件不满足”处理，不能抛异常把整个分组吞掉。
                if(!Version.TryParse(osXN.InnerText?.Trim(), out Version ver)) return false;
                Version osVer = Environment.OSVersion.Version;
                int compare = osVer.CompareTo(ver);
                string symbol = ((XmlElement)osXN).GetAttribute("Compare");
                switch(symbol)
                {
                    case ">":
                        return compare > 0;
                    case "<":
                        return compare < 0;
                    case "=":
                        return compare == 0;
                    case ">=":
                        return compare >= 0;
                    case "<=":
                        return compare <= 0;
                    default:
                        return true;
                }
            }

            foreach(XmlNode osXN in itemXN.SelectNodes("OSVersion"))
            {
                if(!JudgeOne(osXN)) return false;
            }
            return true;
        }

        public static bool FileExists(XmlNode itemXN)
        {
            foreach(XmlNode feXN in itemXN.SelectNodes("FileExists"))
            {
                string path = Environment.ExpandEnvironmentVariables(feXN.InnerText);
                if(!File.Exists(path)) return false;
            }
            return true;
        }

        public static bool JudgeCulture(XmlNode itemXN)
        {
            string culture = itemXN.SelectSingleNode("Culture")?.InnerText;
            if(string.IsNullOrEmpty(culture)) return true;
            if(culture.Equals(AppConfig.Language, StringComparison.OrdinalIgnoreCase)) return true;
            if(culture.Equals(CultureInfo.CurrentUICulture.Name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        public static byte[] ConvertToBinary(string value)
        {
            if(string.IsNullOrWhiteSpace(value)) return null;
            try
            {
                string[] strs = value.Split(' ');
                byte[] bs = new byte[strs.Length];
                for(int i = 0; i < strs.Length; i++)
                {
                    bs[i] = Convert.ToByte(strs[i], 16);
                }
                return bs;
            }
            catch(Exception ex) when(ex is FormatException or OverflowException or ArgumentException) { return null; }
        }

        public static RegistryValueKind GetValueKind(string type, RegistryValueKind defaultKind)
        {
            switch(type?.ToUpperInvariant())
            {
                case "REG_SZ":
                    return RegistryValueKind.String;
                case "REG_BINARY":
                    return RegistryValueKind.Binary;
                case "REG_DWORD":
                    return RegistryValueKind.DWord;
                case "REG_QWORD":
                    return RegistryValueKind.QWord;
                case "REG_MULTI_SZ":
                    return RegistryValueKind.MultiString;
                case "REG_EXPAND_SZ":
                    return RegistryValueKind.ExpandString;
                default:
                    return defaultKind;
            }
        }
    }
}