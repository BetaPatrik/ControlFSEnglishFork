using ControlFS.Application.State;
using ControlFS.Core.Actions;
using ControlFS.Core.Contracts;
using ControlFS.Core.Preview;
using ControlFS.Core.Text;

namespace ControlFS.Application;

/// <summary>
/// Edição leve a partir da visualização de texto (#62). Norte entra na edição; a linha em foco é editada no teclado virtual;
/// Start salva (com confirmação) numa troca atômica que guarda o original ao lado; Voltar com alterações pede confirmação.
/// Binários, arquivos grandes, somente leitura e codificações que não voltam iguais são recusados antes de editar.
/// </summary>
public sealed partial class AppController
{
    /// <summary>A visualização permite tentar editar (texto inteiro na tela, sem erro).</summary>
    private static bool CanOfferEdit(TextPreviewModal modal) =>
        modal is { Editor: null, IsOpeningEditor: false, Error: null, Document: { IsTruncated: false } } && modal.Entry.FullPath is not null;

    private void BeginTextEdit(TextPreviewModal modal)
    {
        if (!CanOfferEdit(modal))
        {
            if (modal.Document is { IsTruncated: true }) StatusMessage = "Only files that fit completely in the viewer can be edited.";
            return;
        }
        modal.IsOpeningEditor = true;
        Track(OpenTextEditorAsync(modal, modal.Entry.FullPath!));
    }

    private async Task OpenTextEditorAsync(TextPreviewModal modal, string path)
    {
        try
        {
            var editor = await Task.Run(() =>
            {
                var info = new FileInfo(path);
                if (info.Attributes.HasFlag(FileAttributes.ReadOnly))
                    throw new PreviewException("This file is read-only: remove the attribute in Windows to edit it.");
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 64 * 1024);
                var document = TextEditDocument.Load(stream);
                return new TextEditor(document, info.Length, info.LastWriteTimeUtc);
            });
            modal.Editor = editor;
            editor.MoveCursor(modal.Top);
            modal.RevealCursor();
            StatusMessage = "Editing: South edits the line, North inserts or deletes, Start saves.";
        }
        catch (PreviewException ex)
        {
            StatusMessage = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = "Could not open for editing: " + ErrorText(ex, "Edit text");
        }
        modal.IsOpeningEditor = false;
        RaiseChanged();
    }

    private void HandleTextEditing(TextPreviewModal modal, TextEditor editor, InputAction action)
    {
        var page = Math.Max(1, modal.PageLines - 1);
        switch (action)
        {
            case InputAction.Back: LeaveTextEdit(modal, editor); return;
            case InputAction.NavigateUp: editor.MoveCursor(editor.Cursor - 1); break;
            case InputAction.NavigateDown: editor.MoveCursor(editor.Cursor + 1); break;
            case InputAction.PageUp: editor.MoveCursor(editor.Cursor - page); break;
            case InputAction.PageDown: editor.MoveCursor(editor.Cursor + page); break;
            case InputAction.PreviousRegion: editor.MoveCursor(0); break;
            case InputAction.NextRegion: editor.MoveCursor(int.MaxValue); break;
            case InputAction.NavigateLeft: modal.ShiftColumns(-TextPreviewModal.ColumnStep); break;
            case InputAction.NavigateRight: modal.ShiftColumns(TextPreviewModal.ColumnStep); break;
            case InputAction.Confirm: EditLine(modal, editor, replace: true, below: false); break;
            case InputAction.OpenContextMenu: ShowLineMenu(modal, editor); break;
            case InputAction.OpenAppMenu: ConfirmSaveText(modal, editor); break;
        }
        modal.RevealCursor();
    }

    /// <summary>Teclado virtual numa linha: a em foco (substituir) ou uma nova acima/abaixo.</summary>
    private void EditLine(TextPreviewModal modal, TextEditor editor, bool replace, bool below)
    {
        var current = editor.Lines[editor.Cursor].Text;
        if (replace && current.Length > TextEditDocument.MaxLineLength)
        {
            StatusMessage = $"Line is too long for the on-screen keyboard (more than {TextEditDocument.MaxLineLength} characters). Use the default app.";
            return;
        }
        var number = editor.Cursor + 1 + (replace ? 0 : below ? 1 : 0);
        var keyboard = new VirtualKeyboard(TextFieldKind.Generic, replace ? $"Line {number}" : $"New line {number}", replace ? current : string.Empty,
            maxLength: TextEditDocument.MaxLineLength);
        KeyboardModal? prompt = null;
        prompt = new KeyboardModal(keyboard, k =>
        {
            // Uma linha nunca ganha quebras (colar com o teclado físico): as quebras continuam as do arquivo.
            var text = k.Text.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);
            CloseModal(prompt!);
            if (replace) editor.ReplaceLine(text);
            else editor.Insert(text, below);
            modal.RevealCursor();
            return Task.CompletedTask;
        });
        PushModal(prompt);
    }

    private void ShowLineMenu(TextPreviewModal modal, TextEditor editor)
    {
        var line = editor.Cursor + 1;
        const string section = "Line", file = "File";
        MenuItem[] items =
        [
            new($"Edit line {line}", () => EditLine(modal, editor, replace: true, below: false), Icon: ActionIcon.Rename, Section: section),
            new("Insert line below…", () => EditLine(modal, editor, replace: false, below: true), Icon: ActionIcon.MoveDown, Section: section),
            new("Insert line above…", () => EditLine(modal, editor, replace: false, below: false), Icon: ActionIcon.MoveUp, Section: section),
            new($"Delete line {line}", () =>
            {
                editor.DeleteLine();
                modal.RevealCursor();
            }, Detail: "Can be undone until saved.", Icon: ActionIcon.Delete, Section: section),
            new("Undo", () =>
            {
                editor.Undo();
                modal.RevealCursor();
            }, editor.CanUndo ? null : "Nothing to undo.", Icon: ActionIcon.Undo, Section: file),
            new("Save…", () => ConfirmSaveText(modal, editor), editor.IsModified ? null : "No changes to save.", Icon: ActionIcon.Accept, Section: file),
            new("Exit editing", () => LeaveTextEdit(modal, editor), Icon: ActionIcon.Close, Section: file),
        ];
        PushModal(new MenuModal($"{modal.Entry.Name} · line {line}", items) { Icon = ActionIcon.Text });
    }

    /// <summary>Sai da edição; com alterações, pergunta antes de descartar (o foco começa em continuar editando).</summary>
    private void LeaveTextEdit(TextPreviewModal modal, TextEditor editor)
    {
        if (!editor.IsModified)
        {
            modal.Editor = null;
            return;
        }
        var dialog = new DialogModal("Discard changes?", [("File", modal.Entry.Name), ("Changed lines", editor.ChangedLines().ToString(System.Globalization.CultureInfo.CurrentCulture))])
        {
            Message = "The file on disk has not been modified.",
        };
        var keep = new DialogOption("Keep editing", DialogOptionKind.Safe, () => CloseModal(dialog), icon: ActionIcon.Back);
        dialog.Options.Add(new DialogOption("Discard", DialogOptionKind.Danger, () =>
        {
            CloseModal(dialog);
            modal.Editor = null;
            StatusMessage = "Changes discarded.";
        }, icon: ActionIcon.Erase));
        dialog.Options.Add(keep);
        dialog.BackOption = keep;
        PushModal(dialog);
    }

    /// <summary>Confirmação antes de substituir o arquivo: o que muda e onde fica a cópia do original.</summary>
    private void ConfirmSaveText(TextPreviewModal modal, TextEditor editor)
    {
        if (!editor.IsModified)
        {
            StatusMessage = "No changes to save.";
            return;
        }
        var path = modal.Entry.FullPath!;
        var dialog = new DialogModal("Save changes?", [
            ("File", modal.Entry.Name),
            ("Changed lines", editor.ChangedLines().ToString(System.Globalization.CultureInfo.CurrentCulture)),
            ("Encoding", editor.Document.EncodingName),
            ("Backup of original", Path.GetFileName(AtomicFileWriter.BackupPathFor(path))),
        ])
        {
            Message = "The file is replaced atomically (never left half-written); the original is kept in a backup alongside it.",
            Icon = ActionIcon.Text,
        };
        var keep = new DialogOption("Keep editing", DialogOptionKind.Safe, () => CloseModal(dialog), icon: ActionIcon.Back);
        dialog.Options.Add(new DialogOption("Save", DialogOptionKind.Primary, () =>
        {
            CloseModal(dialog);
            Track(SaveTextAsync(modal, editor, path, force: false));
        }, icon: ActionIcon.Accept));
        dialog.Options.Add(keep);
        dialog.BackOption = keep;
        PushModal(dialog);
    }

    private enum SaveOutcome
    {
        Saved,
        ChangedOnDisk,
    }

    private async Task SaveTextAsync(TextPreviewModal modal, TextEditor editor, string path, bool force)
    {
        var bytes = editor.Document.Encode(editor.Lines);
        var journal = _temporaries;
        SaveOutcome outcome;
        try
        {
            outcome = await Task.Run(() =>
            {
                var info = new FileInfo(path);
                if (!info.Exists) throw new FileNotFoundException("The file no longer exists.", path);
                if (!force && (info.Length != editor.Length || info.LastWriteTimeUtc != editor.LastWriteUtc)) return SaveOutcome.ChangedOnDisk;
                var temp = AtomicFileWriter.TempPathFor(path);
                using var registration = journal?.Register(temp, TemporaryKind.PartialFile);
                AtomicFileWriter.Replace(path, temp, bytes, AtomicFileWriter.BackupPathFor(path));
                return SaveOutcome.Saved;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // O original está intacto e as alterações continuam na edição.
            ShowError("Could not save", [("File", modal.Entry.Name), ("Your changes", "remain in the editor")], ex, "Save text");
            return;
        }
        if (outcome == SaveOutcome.ChangedOnDisk)
        {
            ConfirmOverwriteChanged(modal, editor, path);
            return;
        }
        modal.Editor = null;
        modal.IsLoading = true;
        StatusMessage = $"Saved. Original kept as {Path.GetFileName(AtomicFileWriter.BackupPathFor(path))}.";
        await LoadTextPreviewAsync(modal, path);
    }

    /// <summary>Outro programa mexeu no arquivo depois que a edição começou: substituir só com confirmação explícita.</summary>
    private void ConfirmOverwriteChanged(TextPreviewModal modal, TextEditor editor, string path)
    {
        var dialog = new DialogModal("File changed on disk", [("File", modal.Entry.Name)])
        {
            Message = "Another program modified this file after you started editing. Saving replaces their version with yours (theirs is moved to the backup copy).",
        };
        var cancel = new DialogOption("Keep editing", DialogOptionKind.Safe, () => CloseModal(dialog), icon: ActionIcon.Back);
        dialog.Options.Add(new DialogOption("Overwrite anyway", DialogOptionKind.Danger, () =>
        {
            CloseModal(dialog);
            Track(SaveTextAsync(modal, editor, path, force: true));
        }, icon: ActionIcon.Replace));
        dialog.Options.Add(cancel);
        dialog.BackOption = cancel;
        PushModal(dialog);
    }
}
