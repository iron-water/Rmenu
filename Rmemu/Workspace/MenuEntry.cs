using Rmemu.Methods;

namespace Rmemu.Workspace;

/// <summary>One immutable registration snapshot. Reading or binding a snapshot never writes the underlying menu.</summary>
internal sealed record MenuEntry(string Id, string Title, string Subtitle, string Source,
    bool? Enabled = null, string ReadOnlyReason = null, ShellTarget Target = null,
    string SearchText = null, string Action = null, object Payload = null, string IconLocation = null)
{
    internal bool CanToggle => Enabled.HasValue && string.IsNullOrEmpty(ReadOnlyReason)
        && (Target != null || Action is "special" or "rule");
}
