using Rmemu.Methods;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Rmemu.Workspace;

internal enum MenuFilter { All, Enabled, Disabled, Unknown, ReadOnly }

internal sealed record MenuRequest(string Scene, string Argument = null, IReadOnlyList<string> Paths = null);

/// <summary>Created and disposed by the UI thread. Superseded async continuations cannot touch a new page.</summary>
internal sealed class PageLifetime : IDisposable
{
    private CancellationTokenSource current;
    private long generation;
    private bool closed;

    internal readonly record struct Visit(long Generation, CancellationToken Token);

    internal Visit Begin()
    {
        ObjectDisposedException.ThrowIf(closed, this);
        var previous = current;
        current = new CancellationTokenSource();
        var next = new Visit(++generation, current.Token);
        previous?.Cancel();
        previous?.Dispose();
        return next;
    }

    internal bool Owns(Visit visit) => !closed && current != null && visit.Generation == generation
        && visit.Token == current.Token && !visit.Token.IsCancellationRequested;

    public void Dispose()
    {
        if(closed) return;
        closed = true;
        current?.Cancel();
        current?.Dispose();
        current = null;
    }
}

internal static class MenuWorkspace
{
    // Serialize legacy dictionary access. Never wait on this semaphore from a UI dispatcher.
    private static readonly SemaphoreSlim CatalogGate = new(1, 1);

    internal static async Task<IReadOnlyList<MenuEntry>> LoadAsync(MenuRequest request, CancellationToken token, bool refresh = false)
    {
        await CatalogGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if(refresh)
                {
                    AppConfig.ReloadConfig();
                    ShellLabels.Invalidate();
                    ModernExtensionCatalog.Invalidate();
                }
                return Load(request, token);
            }, token).ConfigureAwait(false);
        }
        finally { CatalogGate.Release(); }
    }

    private static IReadOnlyList<MenuEntry> Load(MenuRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        IReadOnlyList<MenuEntry> items = request.Scene switch
        {
            "Analyze" => AnalysisCatalog.Analyze(request.Paths ?? Array.Empty<string>(), token),
            "Global" => AnalysisCatalog.All(token),
            "ShellNew" or "SendTo" or "OpenWith" or "WinX" or "IE" or "GuidBlocked" => SpecialCatalog.Load(request.Scene, token),
            "EnhanceMenu" or "DetailedEdit" => RuleCatalog.Load(request.Scene, token),
            _ => ShellCatalog.Load(request.Scene, request.Argument, token)
        };
        token.ThrowIfCancellationRequested();
        return items;
    }

    internal static IReadOnlyList<MenuEntry> Filter(IReadOnlyList<MenuEntry> rows, string query,
        MenuFilter filter, bool hideDisabled, CancellationToken token = default)
    {
        var terms = (query ?? string.Empty).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        if(terms.Length == 0 && filter == MenuFilter.All && !hideDisabled) return rows;
        var list = new List<MenuEntry>();
        foreach(var entry in rows)
        {
            token.ThrowIfCancellationRequested();
            if(hideDisabled && entry.Enabled == false && filter != MenuFilter.Disabled) continue;
            if(filter switch
            {
                MenuFilter.Enabled => entry.Enabled != true,
                MenuFilter.Disabled => entry.Enabled != false,
                MenuFilter.Unknown => entry.Enabled.HasValue,
                MenuFilter.ReadOnly => entry.CanToggle || (entry.Action is "rule-edit" or "blocked") && string.IsNullOrEmpty(entry.ReadOnlyReason),
                _ => false
            }) continue;
            bool Match(string term) => Contains(entry.Title, term) || Contains(entry.Subtitle, term)
                || Contains(entry.Source, term) || Contains(entry.SearchText, term)
                || Contains(entry.ReadOnlyReason, term) || Contains(entry.Target?.RegPath, term);
            if(terms.Length == 0 || terms.All(Match)) list.Add(entry);
        }
        return list;
    }

    private static bool Contains(string text, string term) => text?.Contains(term, StringComparison.CurrentCultureIgnoreCase) == true;

    // A search template is data from the editable INI. Keep the query out of the URI authority.
    internal static bool TrySearchAddress(string template, string query, out Uri address)
    {
        address = null;
        if(string.IsNullOrWhiteSpace(query) || query.Length > 512 || query.Any(char.IsControl)
            || string.IsNullOrEmpty(template) || template.Length > 2048 || template.Any(char.IsControl)
            || template.Contains('\\') || !template.Contains("%s", StringComparison.Ordinal)) return false;
        if(!Uri.TryCreate(template.Replace("%s", "one"), UriKind.Absolute, out var sample)
            || sample.Scheme is not ("https" or "http") || string.IsNullOrEmpty(sample.Host) || sample.UserInfo.Length != 0
            || !Uri.TryCreate(template.Replace("%s", "two"), UriKind.Absolute, out var check)
            || !string.Equals(sample.Authority, check.Authority, StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(template.Replace("%s", Uri.EscapeDataString(query)), UriKind.Absolute, out var result)
            || !string.Equals(result.Authority, sample.Authority, StringComparison.OrdinalIgnoreCase)
            || result.Scheme != sample.Scheme || result.UserInfo.Length != 0) return false;
        address = result;
        return true;
    }

    internal static void Toggle(MenuEntry entry)
    {
        if(!entry.CanToggle) throw new InvalidOperationException(entry.ReadOnlyReason ?? entry.Title);
        bool expected = entry.Enabled.Value;
        if(entry.Target != null) entry.Target.SetVisibility(expected, !expected);
        else if(entry.Action == "special") SpecialCatalog.Toggle(entry, !expected);
        else if(entry.Action == "rule") RuleCatalog.Toggle(entry, !expected);
        else throw new InvalidOperationException(entry.Title);
    }
}
