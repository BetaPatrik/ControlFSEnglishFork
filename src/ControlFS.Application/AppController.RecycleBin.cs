using ControlFS.Application.State;
using ControlFS.Core.Actions;
using ControlFS.Core.Contracts;
using ControlFS.Core.Models;
using ControlFS.Core.Text;

namespace ControlFS.Application;

/// <summary>
/// Lixeira do Windows como local do navegador: lista os itens com o local original e a data da exclusão; Sul/A (ou
/// Norte) num item oferece Restaurar e Excluir permanentemente. Marcar funciona para agir em vários. Excluir de vez
/// sempre pergunta antes, com o foco em "Cancelar". Restaurar nunca sobrescreve o que estiver no local original.
/// </summary>
public sealed partial class AppController
{
    private readonly IRecycleBin? _recycleBin;

    private IEnumerable<FileEntry> RecycleBinPlace()
    {
        if (_recycleBin is null) yield break;
        yield return new FileEntry(RecycleBinLocation.PlaceId, "Recycle Bin", EntryKind.KnownFolder, Detail: "Deleted items: restore or permanently delete");
    }

    private void OpenRecycleBin() => OpenVirtual(RecycleBinLocation.Instance);

    /// <summary>Abre um local virtual (Lixeira, Meu computador) no navegador a partir do início, sem histórico.</summary>
    private void OpenVirtual(Location location)
    {
        Browser.Back.Clear();
        Browser.Forward.Clear();
        Browser.Location = null;
        Screen = Screen.Browser;
        Track(NavigateAsync(Browser, location, pushHistory: false));
    }

    /// <summary>
    /// Itens da Lixeira na lista: sem caminho físico (nada de abrir, copiar ou renomear), com a pasta de origem em
    /// <see cref="FileEntry.FoundIn"/> e a data da exclusão como data do item. Mais recentes primeiro na ordem por data.
    /// </summary>
    private static List<FileEntry> RecycledEntries(IReadOnlyList<RecycledItem> items) =>
        [.. items.Select(item => new FileEntry(item.Id, item.Name, item.IsDirectory ? EntryKind.Directory : EntryKind.File,
            Size: item.Size, Modified: item.DeletedAt, FoundIn: Path.GetDirectoryName(item.OriginalPath) ?? item.OriginalPath,
            BlockedReason: item.Problem))];

    private void ShowRecycleBinMenu(PaneState pane)
    {
        if (pane.IsLoading || _recycleBin is null) return;
        var marked = pane.List.SelectedEntries;
        var targets = marked.Count > 0 ? marked : pane.List.Focused is { } focused ? [focused] : [];
        var items = new List<MenuItem>();
        if (targets.Count > 0)
        {
            var restorable = targets.Where(t => !t.IsBlocked).ToList();
            var single = targets.Count == 1;
            items.Add(new MenuItem(single ? "Restore" : $"Restore {Plural.Of(restorable.Count, "item", "items")}", () => Restore(pane, restorable),
                restorable.Count == 0 ? targets[0].BlockedReason : null, single ? "To " + OriginalPath(targets[0]) : "Each item returns to the folder it came from.", Icon: ActionIcon.Restore));
            items.Add(new MenuItem(single ? "Delete permanently…" : $"Delete {Plural.Of(targets.Count, "item", "items")} permanently…", () => ConfirmPurge(pane, targets), Icon: ActionIcon.DeleteForever));
            if (targets.Count == 1) items.Add(new MenuItem("Properties", () => ShowRecycledProperties(targets[0]), Icon: ActionIcon.Properties));
        }
        items.AddRange(SelectionItems(pane));
        items.Add(new MenuItem("Refresh", () => Refresh(pane), Icon: ActionIcon.Refresh));
        PushModal(new MenuModal(marked.Count > 0 ? $"{Plural.Of(marked.Count, "item", "items")} selected" : targets.Count == 1 ? targets[0].Name : "Recycle Bin", items) { Icon = ActionIcon.RecycleBin });
    }

    private static string OriginalPath(FileEntry entry) => Path.Join(entry.FoundIn, entry.Name);

    private void ShowRecycledProperties(FileEntry entry)
    {
        var lines = new List<(string, string)>
        {
            ("Name", entry.Name),
            ("Original location", entry.FoundIn ?? "—"),
            ("Type", entry.IsContainer ? "Folder" : entry.Extension.Length > 0 ? $"{entry.Extension} file" : "File"),
        };
        if (entry.Size is long size) lines.Add(("Size", $"{FormatBytes(size)} ({size:N0} bytes)"));
        if (entry.Modified is { } deleted) lines.Add(("Deleted on", deleted.LocalDateTime.ToString("g")));
        if (entry.BlockedReason is { } problem) lines.Add(("Warning", problem));
        ShowMessage("Properties", lines, icon: ActionIcon.Properties);
    }

    private void Restore(PaneState pane, IReadOnlyList<FileEntry> entries)
    {
        var ids = entries.Select(e => (e.Id, e.Name)).ToList();
        Track(RunOnBinAsync(pane, ids, id => _recycleBin!.Restore(id), done => done == 1 ? "1 item restored to its original location." : $"{done} items restored to their original locations.",
            "Some items were not restored"));
    }

    private void ConfirmPurge(PaneState pane, IReadOnlyList<FileEntry> entries)
    {
        var names = entries.Select(e => e.Name).Take(3).ToList();
        var itemsText = string.Join(", ", names) + (entries.Count > 3 ? $" and {entries.Count - 3} more" : string.Empty);
        var dialog = new DialogModal($"Permanently delete {Plural.Of(entries.Count, "item", "items")}?", [("Items", itemsText), ("Location", "Recycle Bin")], sensitive: true)
        {
            Message = "These items will be removed from the Recycle Bin and cannot be undone.",
        };
        var cancel = new DialogOption("Cancel", DialogOptionKind.Safe, () => CloseModal(dialog), icon: ActionIcon.Cancel);
        dialog.Options.Add(cancel);
        dialog.Options.Add(new DialogOption("Delete permanently", DialogOptionKind.Danger, () =>
        {
            CloseModal(dialog);
            var ids = entries.Select(e => (e.Id, e.Name)).ToList();
            Track(RunOnBinAsync(pane, ids, id => _recycleBin!.DeletePermanently(id),
                done => done == 1 ? "1 item permanently deleted." : $"{done} items permanently deleted.", "Some items were not deleted"));
        }, icon: ActionIcon.DeleteForever));
        dialog.BackOption = cancel;
        dialog.FocusIndex = 0;
        PushModal(dialog);
    }

    /// <summary>Um item por vez, fora da thread de UI; falhas viram uma lista com o motivo de cada uma. A lista é recarregada no fim.</summary>
    private async Task RunOnBinAsync(PaneState pane, List<(string Id, string Name)> items, Action<string> action, Func<int, string> summary, string failureTitle)
    {
        var failures = new List<(string, string)>();
        var done = 0;
        foreach (var (id, name) in items)
        {
            try
            {
                await Task.Run(() => action(id));
                done++;
            }
            catch (FileOperationException ex)
            {
                failures.Add((name, ex.Message));
            }
        }
        pane.List.ClearSelection();
        if (pane.Location is RecycleBinLocation) await NavigateAsync(pane, RecycleBinLocation.Instance, pushHistory: false, pane.List.FocusedId);
        if (failures.Count > 0) ShowMessage(failureTitle, failures, done > 0 ? summary(done) : null, icon: ActionIcon.Error);
        else SetStatus(summary(done));
    }
}
