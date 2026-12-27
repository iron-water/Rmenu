using System.IO;
using System.Resources;
using System.Text;

namespace Rmemu.Properties;

// Text fallback data comes from the same five files that seed the portable Config directory.
internal static class Resources
{
    internal static string AppLanguageDic => Read("AppLanguageDic.ini");
    internal static string GuidInfosDic => Read("GuidInfosDic.ini");
    internal static string UwpModeItemsDic => Read("UwpModeItemsDic.xml");
    internal static string DetailedEditDic => Read("DetailedEditDic.xml");
    internal static string EnhanceMenusDic => Read("EnhanceMenusDic.xml");

    private static string Read(string name)
    {
        using Stream stream = typeof(Resources).Assembly.GetManifestResourceStream("Rmemu.Texts." + name)
            ?? throw new MissingManifestResourceException(name);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
