using Microsoft.UI.Xaml;
using Rmemu.Methods;
using Rmemu.Workspace;
using System.ComponentModel;

namespace Rmemu.WinUI.Views;

// Only presentation values cross the XAML boundary. The payload and write target stay internal.
public sealed partial class RowPresentation : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs AllProperties = new(string.Empty);

    internal RowPresentation(MenuEntry entry) => Entry = entry;

    internal MenuEntry Entry { get; private set; }
    internal bool AmbiguousId { get; set; }
    public event PropertyChangedEventHandler PropertyChanged;

    internal bool Refresh(MenuEntry entry)
    {
        var old = Entry;
        Entry = entry; // Always retain the latest backend target, even if the presentation did not change.
        if(ReferenceEquals(old, entry) || (old.Title == entry.Title && old.Subtitle == entry.Subtitle
            && old.Source == entry.Source && old.Enabled == entry.Enabled && old.ReadOnlyReason == entry.ReadOnlyReason
            && old.Action == entry.Action && old.CanToggle == entry.CanToggle && old.Target == entry.Target
            && (old.Payload is ModernExtensionEntry { IsPackaged: true }) == (entry.Payload is ModernExtensionEntry { IsPackaged: true }))) return false;
        PropertyChanged?.Invoke(this, AllProperties);
        return true;
    }

    public string Title => string.IsNullOrWhiteSpace(Entry.Title) ? AppString.W("UnnamedMenu") : Entry.Title;
    public string Subtitle => Entry.Subtitle == Entry.ReadOnlyReason ? string.Empty : Entry.Subtitle ?? string.Empty;
    public string Source => Entry.Source == Subtitle ? string.Empty : Entry.Source ?? string.Empty;
    public string Glyph => Entry switch
    {
        { Payload: ModernExtensionEntry { IsPackaged: true } } => "\uECAA",
        { Target.HandlerId: not null } => "\uE774",
        { Target: not null } => "\uE756",
        { Action: "rule" or "rule-edit" } => "\uE9E9",
        { Action: "blocked" } => "\uE72E",
        { Action: "special" } => "\uE8B7",
        _ => "\uE946"
    };
    public bool CanToggle => !AmbiguousId && Entry.CanToggle;
    public string State => Entry.Enabled switch
    {
        true => AppString.W("Enabled"),
        false => AppString.W("Disabled"),
        null when Entry.Action == "blocked" && string.IsNullOrEmpty(Entry.ReadOnlyReason) => Texts.Pick("已屏蔽", "Blocked"),
        null when Entry.Payload is ModernExtensionEntry { IsPackaged: true } => Texts.Pick("应用声明", "Declared"),
        null when Entry.Action == "rule-edit" && string.IsNullOrEmpty(Entry.ReadOnlyReason) => Texts.Pick("编辑", "Edit"),
        null when !string.IsNullOrEmpty(Entry.Action) && string.IsNullOrEmpty(Entry.ReadOnlyReason) => Texts.Pick("查看", "View"),
        _ => Texts.Pick("状态未知", "Unknown")
    };

    public string Reason
    {
        get
        {
            string reason = Entry.ReadOnlyReason;
            if(string.IsNullOrWhiteSpace(reason) && AmbiguousId)
                reason = Texts.Pick("项目标识缺失或重复，请刷新后核对。", "Missing or duplicate ID. Refresh to verify this item.");
            if(string.IsNullOrWhiteSpace(reason) && Entry.Enabled.HasValue && !CanToggle)
                reason = AppString.W("NoSafeRestore");
            return string.IsNullOrWhiteSpace(reason) ? string.Empty : Texts.Pick("只读", "Read-only") + " · " + reason;
        }
    }

    // Keep technical paths and the original reason intact for accessibility, hover and the details dialog.
    public string Summary => string.IsNullOrWhiteSpace(Subtitle) ? Source : Subtitle;
    public Visibility SummaryVisibility => Show(!string.IsNullOrWhiteSpace(Summary));
    public string Note => Entry.Payload is ModernExtensionEntry { IsPackaged: true }
        ? Texts.Pick("只读 · 实际显示由应用与资源管理器决定", "Read-only · Visibility depends on the app and Explorer")
        : !string.IsNullOrWhiteSpace(Source) && Reason.EndsWith(Source, System.StringComparison.OrdinalIgnoreCase)
            ? Reason[..^Source.Length].TrimEnd(' ', ':', '：') : Reason;
    public Visibility ReasonVisibility => Show(Reason.Length > 0);
    public Visibility SwitchVisibility => Show(Entry.Enabled.HasValue);
    public double SwitchOpacity => CanToggle ? 1 : 0.55;
    public Visibility OnVisibility => Show(Entry.Enabled == true);
    public HorizontalAlignment KnobAlignment => Entry.Enabled == true ? HorizontalAlignment.Right : HorizontalAlignment.Left;

    public string Description => string.Join("\n", Title, Subtitle, Source, Reason).Replace("\n\n", "\n").TrimEnd();
    public string ToggleId => "Toggle." + Entry.Id;
    public string ToggleName => Title + " · " + State + (CanToggle ? " · " + ToggleAction : string.Empty);
    public string ToggleHelp => CanToggle ? AppString.W("ToggleHint", State, ToggleAction) : Reason;
    private string ToggleAction => AppString.W(Entry.Enabled == true ? "DisableItem" : "EnableItem");
    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    public override string ToString() => Title + " · " + State;
}
