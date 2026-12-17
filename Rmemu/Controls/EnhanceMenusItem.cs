using Rmemu.Platform;
using Rmemu.Controls.Interfaces;
using Rmemu.Methods;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;

namespace Rmemu.Controls
{
    sealed class EnhanceShellItem : FoldSubItem, IChkVisibleItem
    {
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string RegPath { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public XmlElement ItemXE { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public VisibleCheckBox ChkVisible { get; set; }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool ItemVisible
        {
            get
            {
                using(RegistryKey key = RegistryEx.GetRegistryKey(RegPath))
                    return key != null;
            }
            set
            {
                if(value)
                {
                    if(!IsSafeRegistryKeyName(RegistryEx.GetKeyName(RegPath))) throw new InvalidDataException(AppString.W("UnsafeDictKey"));
                    WriteSubKeysValue(ItemXE, RegPath);
                    // 用户自己勾选的增强项：整棵子树写完后同步进守护基线（内部还有直接写 RegistryKey 的属性写入）。
                    ContextGuard.NoteOwnChange(RegPath);
                }
                else RegistryEx.DeleteKeyTree(RegPath);
            }
        }

        private static bool IsSafeRegistryKeyName(string name) => DictionarySafety.IsSafeKeyName(name);

        public EnhanceShellItem()
        {
            ChkVisible = new VisibleCheckBox(this);
            this.Indent();
        }

        private static void WriteAttributesValue(XmlNode valueXN, string regPath)
        {
            if(valueXN == null) return;
            if(!XmlDicHelper.FileExists(valueXN)) return;
            if(!XmlDicHelper.JudgeCulture(valueXN)) return;
            if(!XmlDicHelper.JudgeOSVersion(valueXN)) return;
            using(RegistryKey key = RegistryEx.GetRegistryKey(regPath, true, true))
            {
                foreach(XmlNode xn in valueXN.ChildNodes)
                {
                    if(xn is XmlComment) continue;
                    if(!XmlDicHelper.FileExists(xn)) continue;
                    if(!XmlDicHelper.JudgeCulture(xn)) continue;
                    if(!XmlDicHelper.JudgeOSVersion(xn)) continue;
                    foreach(XmlAttribute xa in xn.Attributes)
                    {
                        switch(xn.Name)
                        {
                            case "REG_SZ":
                                key.SetValue(xa.Name, Environment.ExpandEnvironmentVariables(xa.Value), RegistryValueKind.String);
                                break;
                            case "REG_EXPAND_SZ":
                                key.SetValue(xa.Name, xa.Value, RegistryValueKind.ExpandString);
                                break;
                            case "REG_BINARY":
                                key.SetValue(xa.Name, XmlDicHelper.ConvertToBinary(xa.Value), RegistryValueKind.Binary);
                                break;
                            case "REG_DWORD":
                                int num = xa.Value.ToLowerInvariant().StartsWith("0x") ? 16 : 10;
                                key.SetValue(xa.Name, Convert.ToInt32(xa.Value, num), RegistryValueKind.DWord);
                                break;
                        }
                    }
                }
            }
        }

        private static void WriteSubKeysValue(XmlNode keyXN, string regPath)
        {
            if(keyXN == null) return;
            if(!XmlDicHelper.FileExists(keyXN)) return;
            if(!XmlDicHelper.JudgeCulture(keyXN)) return;
            if(!XmlDicHelper.JudgeOSVersion(keyXN)) return;
            string defaultValue = ((XmlElement)keyXN).GetAttribute("Default");
            if(!defaultValue.IsNullOrWhiteSpace())
            {
                defaultValue = Environment.ExpandEnvironmentVariables(defaultValue);
                RegistryEx.SetValue(regPath, "", defaultValue);
            }
            else if(keyXN.Name == "Command")
            {
                //按照规则Command节点无默认值则创建文件
                WriteCommandValue(keyXN, regPath);
            }
            WriteAttributesValue(keyXN.SelectSingleNode("Value"), regPath);

            XmlNode subKeyXN = keyXN.SelectSingleNode("SubKey");
            if(subKeyXN != null)
            {
                foreach(XmlNode xn in subKeyXN.ChildNodes)
                {
                    if(xn is XmlComment) continue;
                    if(!IsSafeRegistryKeyName(xn.Name)) throw new InvalidDataException(AppString.W("UnsafeDictKeyAt", xn.Name));
                    WriteSubKeysValue(xn, $@"{regPath}\{xn.Name}");
                }
            }
        }

        private static void WriteCommandValue(XmlNode cmdXE, string regPath)
        {
            XmlElement fnXE = (XmlElement)cmdXE.SelectSingleNode("FileName");
            XmlElement argXE = (XmlElement)cmdXE.SelectSingleNode("Arguments");
            XmlElement seXE = (XmlElement)cmdXE.SelectSingleNode("ShellExecute");

            string command;
            string fileName = fnXE?.InnerText.Trim();
            string arguments = argXE?.InnerText.Trim();
            if(string.IsNullOrEmpty(fileName)) fileName = CreateCommandFile(fnXE);
            if(string.IsNullOrEmpty(arguments)) arguments = CreateCommandFile(argXE);
            fileName = Environment.ExpandEnvironmentVariables(fileName);
            arguments = Environment.ExpandEnvironmentVariables(arguments);
            string prefix = argXE?.GetAttribute("Prefix");//参数前缀
            string suffix = argXE?.GetAttribute("Suffix");//参数后缀
            arguments = prefix + arguments + suffix;
            if(seXE != null)
            {
                string verb = seXE.HasAttribute("Verb") ? seXE.GetAttribute("Verb") : "open";
                int windowStyle = seXE.HasAttribute("WindowStyle") ? Convert.ToInt32(seXE.GetAttribute("WindowStyle")) : 1;
                string directory = Environment.ExpandEnvironmentVariables(seXE.GetAttribute("Directory"));
                command = ShellExecuteDialog.GetCommand(fileName, arguments, verb, windowStyle, directory);
            }
            else
            {
                command = fileName;
                if(arguments != string.Empty) command += $" {arguments}";
            }
            RegistryEx.SetValue(regPath, "", command);
        }

        private static string CreateCommandFile(XmlNode xe)
        {
            string path = string.Empty;
            if(xe == null) return path;
            foreach(XmlElement cfXE in xe.SelectNodes("CreateFile"))
            {
                if(!XmlDicHelper.FileExists(cfXE)) continue;
                if(!XmlDicHelper.JudgeCulture(cfXE)) continue;
                if(!XmlDicHelper.JudgeOSVersion(cfXE)) continue;
                string fileName = cfXE.GetAttribute("FileName");
                string content = cfXE.GetAttribute("Content");
                //字典可从网络更新：文件名不得包含路径成分或上级引用，只能落在 Config\\Programs 下。
                if(!DictionarySafety.TryResolveContainedFile(AppConfig.ProgramsDir, fileName, out string filePath)) continue;
                string extension = Path.GetExtension(fileName).ToLowerInvariant();
                if(path == string.Empty) path = filePath;
                Encoding encoding;
                switch(extension)
                {
                    case ".bat":
                    case ".cmd":
                        encoding = CodePagesEncodingProvider.Instance.GetEncoding(0);
                        break;
                    default:
                        encoding = Encoding.Unicode;
                        break;
                }
                File.Delete(filePath);
                File.WriteAllText(filePath, content, encoding);
                Directory.CreateDirectory(AppConfig.ProgramsDir);

            }
            return path;
        }
    }

    sealed class EnhanceShellExItem : FoldSubItem, IChkVisibleItem
    {
        public string RegPath => $@"{ShellExPath}\ContextMenuHandlers\{DefaultKeyName}";
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string ShellExPath { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public string DefaultKeyName { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public Guid Guid { get; set; }
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public VisibleCheckBox ChkVisible { get; set; }

        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        public bool ItemVisible
        {
            get => ShellExItem.GetPathAndGuids(ShellExPath).Values.Contains(Guid);
            set
            {
                if(value)
                {
                    if(!DictionarySafety.IsSafeKeyName(DefaultKeyName)) throw new InvalidDataException(AppString.W("UnsafeDictKey"));
                    string regPath = ObjectPath.GetNewPathWithIndex(this.RegPath, ObjectPath.PathType.Registry);
                    RegistryEx.SetValue(regPath, "", this.Guid.ToString("B"));
                }
                else
                {
                    Dictionary<string, Guid> dic = ShellExItem.GetPathAndGuids(ShellExPath);
                    foreach(string regPath in dic.Keys)
                    {
                        if(dic[regPath].Equals(this.Guid))
                            RegistryEx.DeleteKeyTree(regPath);
                    }
                }
            }
        }

        public EnhanceShellExItem()
        {
            ChkVisible = new VisibleCheckBox(this);
            this.Indent();
        }
    }
}