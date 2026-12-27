using Microsoft.Win32;
using Rmemu.Methods;
using Rmemu.Platform;
using System;
using System.IO;
using System.Linq;
using System.Threading;

namespace Rmemu.Workspace;

// SendTo recipients are not .lnk files: their icons belong to an existing file class, not the file.
// Never create a class, derive an arbitrary registry path from a label, or take ownership of a key.
internal sealed class RecipientIcon
{
    private readonly string extension, user, machine;
    private readonly Guid? fixture;
    private readonly RegistryHistoryNode snapshot;
    private readonly string className;
    internal string Storage { get; }
    internal string Location { get; }
    internal bool SystemWide => Storage.StartsWith(machine + "\\", StringComparison.OrdinalIgnoreCase);
    internal bool Writable => fixture.HasValue || SystemWide == ChangeHistory.IsElevated;

    private RecipientIcon(string ext, Guid? test)
    {
        fixture = test;
        extension = ext;
        string root = $@"HKEY_CURRENT_USER\Software\Rmemu.Regression.Recipient.{test:N}";
        user = test.HasValue ? root + @"\User" : @"HKEY_CURRENT_USER\Software\Classes";
        machine = test.HasValue ? root + @"\Machine" : @"HKEY_LOCAL_MACHINE\Software\Classes";
        (className, Storage) = Resolve();
        snapshot = ChangeHistory.CaptureSnapshot(Storage, shallow: true) ?? throw Changed();
        var value = snapshot.Values.SingleOrDefault(v => v.Name == "");
        if(value?.Kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString)) throw Changed();
        Location = value.Data.Single();
    }

    internal static RecipientIcon Read(string path)
    {
        if(!FileVisibility.IsRecipient(path) || !string.Equals(Path.GetDirectoryName(path), SpecialCatalog.MenuFolder("SendTo"), StringComparison.OrdinalIgnoreCase)
            || FileVisibility.TestRoot != null) return null;
        try { return new RecipientIcon(Path.GetExtension(path), null); }
        catch(Exception ex) when(ShellCatalog.IsReadError(ex)) { return null; }
    }

    internal static RecipientIcon InspectFixture(string ext, Guid id) => new(ext, id);
    private static IOException Changed() => new(AppString.W("KeyChangedElsewhere"));

    private (string Class, string Storage) Resolve()
    {
        if(!FileVisibility.IsRecipient("target" + extension) || Path.GetExtension("target" + extension) != extension) throw Changed();
        string OneStore(string relative)
        {
            using var own = RegistryEx.GetRegistryKey(user + "\\" + relative);
            using var common = RegistryEx.GetRegistryKey(machine + "\\" + relative);
            if((own == null) == (common == null)) throw Changed();
            return (own ?? common).Name;
        }
        string registration = OneStore(extension);
        using var key = RegistryEx.GetRegistryKey(registration);
        if(key?.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string type
            || !type.StartsWith(@"CLSID\", StringComparison.OrdinalIgnoreCase) || !Guid.TryParseExact(type[6..], "B", out Guid id)
            || id == Guid.Empty || !string.Equals(type, $@"CLSID\{id:B}", StringComparison.OrdinalIgnoreCase)) throw Changed();
        string storage = OneStore(type + @"\DefaultIcon");
        // A user association may not redirect an administrator to an unrelated machine class.
        if(registration.StartsWith(user + "\\", StringComparison.OrdinalIgnoreCase) != storage.StartsWith(user + "\\", StringComparison.OrdinalIgnoreCase)) throw Changed();
        return (type, storage);
    }

    internal bool Apply(string location)
    {
        if(!Writable) throw new UnauthorizedAccessException(AppString.W("WriteAccessDenied", Storage));
        if(!ShellLabels.TryParseIcon(location, out string path, out int index)) throw new InvalidDataException(AppString.W("RecordPathInvalid"));
        string proposed = path + "," + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if(proposed == Location) return false;
        var after = ChangeHistory.CloneNode(snapshot);
        after.Values.RemoveAll(v => v.Name == "");
        after.Values.Add(ChangeHistory.EncodeValue("", RegistryValueKind.String, proposed));
        return SourceInspection.WithLocalObject(path, false, CancellationToken.None, _ =>
        {
            void CheckSource()
            {
                if(Resolve() != (className, Storage)) throw Changed();
            }
            CheckSource();
            if(!ChangeHistory.TryApplyChanges("SendTo · " + extension + " · DefaultIcon", Storage,
                [ChangeHistory.PlanChange(Storage, snapshot, after)], out string error, CheckSource)) throw new IOException(error);
            return true;
        });
    }
}
