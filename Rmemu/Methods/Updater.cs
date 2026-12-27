using Rmemu.Platform;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Rmemu.Methods;

/// <summary>Updates installed dictionaries and languages only. The host presents the result.</summary>
internal static class Updater
{
    private static int updating;
    internal static bool IsUpdating => Volatile.Read(ref updating) != 0;

    internal static bool IsUpdateDue(DateTime lastCheck, int frequency, DateTime today)
        => frequency >= 0 && (today.Date - lastCheck.Date).TotalDays >= frequency;

    internal static Task<string> PeriodicUpdateAsync() =>
        IsUpdateDue(AppConfig.LastCheckUpdateTime, AppConfig.UpdateFrequency, DateTime.Today)
            ? UpdateFilesAsync() : Task.FromResult<string>(null);

    // The same gate covers both triggers. Acquire it before yielding so a configuration
    // move cannot start in the gap between scheduling and beginning the downloads.
    internal static async Task<string> UpdateFilesAsync(Func<string, Task<string>> download = null)
    {
        if(Interlocked.CompareExchange(ref updating, 1, 0) != 0) return AppString.W("UpdateBusy");
        try
        {
            using var client = download == null ? new UAWebClient() : null;
            return await Task.Run(() => DownloadFilesAsync(download ?? client.GetWebStringAsync)).ConfigureAwait(false);
        }
        catch(Exception error) { return AppString.W("DictUpdateFailed") + error.Message; }
        finally { Volatile.Write(ref updating, 0); }
    }

    private static async Task<string> DownloadFilesAsync(Func<string, Task<string>> download)
    {
        var files = new List<(string Path, string Url, string Root)>
        {
            (AppConfig.WebGuidInfosDic, AppConfig.GithubTexts, null),
            (AppConfig.WebEnhanceMenusDic, AppConfig.GithubTexts, "Data"),
            (AppConfig.WebDetailedEditDic, AppConfig.GithubTexts, "Data"),
            (AppConfig.WebUwpModeItemsDic, AppConfig.GithubTexts, "Scene")
        };
        foreach(string path in Directory.EnumerateFiles(AppConfig.LangsDir, "*.ini"))
            if(AppConfig.TryLanguageFile(Path.GetFileName(path), out string language))
                files.Add((language, AppConfig.GithubLangsRawDir, null));

        var failures = new string[files.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, files.Count), new ParallelOptions { MaxDegreeOfParallelism = 4 },
            async (index, _) =>
            {
                var (path, url, root) = files[index];
                string name = Path.GetFileName(path);
                try
                {
                    string source = url == AppConfig.GithubLangsRawDir && name.Equals("ar-DZ.ini", StringComparison.OrdinalIgnoreCase)
                        ? "ar-DZ عربية" : name;
                    string contents = await download(url + "/" + Uri.EscapeDataString(source)).ConfigureAwait(false);
                    if(url == AppConfig.GithubLangsRawDir) ReadLanguage(contents);
                    else if(root == null && (!UAWebClient.IsValidText(contents)
                        || !new IniReader(new StringBuilder(contents)).Sections.Any(id => Guid.TryParse(id, out Guid _))))
                        throw InvalidContent("INI [GUID]");
                    if(!UAWebClient.WriteDownloadedText(path, contents, root))
                        throw InvalidContent(root == null ? "INI" : $"XML <{root}>");
                }
                catch(Exception error) { failures[index] = $"{name} — {error.Message}"; }
            }).ConfigureAwait(false);

        // Never postpone a retry after a partial update or an unverified write.
        if(failures.Any(error => error != null))
            return AppString.W("DictUpdateFailed") + string.Join(Environment.NewLine, failures.Where(error => error != null));
        AppConfig.LastCheckUpdateTime = DateTime.Today;
        return null;
    }

    private static InvalidDataException InvalidContent(string expected) => new($"{AppString.W("VerifyFailed")} ({expected})");

    internal static IniReader ReadLanguage(string contents)
    {
        if(!UAWebClient.IsValidText(contents)) throw InvalidContent("INI");
        var language = new IniReader(new StringBuilder(contents));
        if(string.IsNullOrWhiteSpace(language.GetValue("General", "Language")))
            throw InvalidContent("INI [General] Language");
        return language;
    }
}
