using Microsoft.Win32;

namespace Rmemu.Methods;

internal static partial class ChangeHistory
{
    // Keep dictionary values and the other workspace policy editors on the journal's exact value codec.
    internal static RegistryHistoryValue EncodeRuleValue(string name, RegistryValueKind kind, object value)
        => EncodeValue(name, kind, value);

    internal static bool SameRuleTemplate(RegistryHistoryNode left, RegistryHistoryNode right) => Equal(left, right);
}
