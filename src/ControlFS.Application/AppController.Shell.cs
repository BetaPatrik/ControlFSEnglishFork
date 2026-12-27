using ControlFS.Application.State;
using ControlFS.Core.Actions;
using ControlFS.Core.Contracts;
using ControlFS.Core.Models;
using ControlFS.Core.Policies;
using ControlFS.Core.Text;

namespace ControlFS.Application;

public sealed partial class AppController
{
    private const string LeavingNotice = "Opened in another Windows app — it may not work with a controller. Return with Alt+Tab or the system button.";

    private string? ShellUnavailable => _shell is null ? "Opening with Windows is not available in this build." : null;

    /// <summary>
    /// Abre um arquivo físico com o programa padrão do Windows. Tipos que executam código exigem confirmação explícita,
    /// que começa em "Cancelar". Nunca é chamado automaticamente (ex.: após extrair).
    /// </summary>
    internal void OpenExternally(FileEntry entry, string path)
    {
        if (_shell is null)
        {
            ShowProperties(entry);
            return;
        }
        if (!ExecutableFiles.IsPotentiallyExecutable(path))
        {
            RecordRecentFile(path);
            RunShell(s => s.Open(path), external: true);
            return;
        }
        // Jogo da Steam: continua pedindo confirmação (um .url é um arquivo comum; qualquer um pode deixar um na Área de
        // trabalho), mas mostra o que ele abre. O Windows entrega o próprio arquivo à Steam; nada é montado a partir dele.
        var game = entry is { IsSteamGame: true, Shortcut.Url: { } target } ? target : null;
        var dialog = game is not null
            ? new DialogModal("Open this Steam game?",
            [
                ("Game", EntryText.DisplayName(entry)),
                ("File", entry.Name),
                ("Opens", ShortText(game)),
            ], sensitive: true)
            {
                Message = "Windows hands the shortcut to Steam. Only continue if you trust the source of this shortcut.",
            }
            : new DialogModal("Run this file?",
            [
                ("File", entry.Name),
                ("Folder", Path.GetDirectoryName(path) ?? "—"),
                ("Type", $"{Path.GetExtension(path)} — may run programs or modify the system"),
            ], sensitive: true)
            {
                Message = "Only continue if you trust the source of this file. Windows may ask for additional confirmations (SmartScreen, UAC) outside ControlFS.",
            };
        var cancel = new DialogOption("Cancel", DialogOptionKind.Safe, () => CloseModal(dialog), icon: ActionIcon.Cancel);
        dialog.Options.Add(cancel);
        dialog.Options.Add(new DialogOption(game is not null ? "Play" : "Run", DialogOptionKind.Danger, () =>
        {
            CloseModal(dialog);
            RecordRecentFile(path);
            RunShell(s => s.Open(path), external: true);
        }, icon: game is not null ? ActionIcon.Game : ActionIcon.Run));
        dialog.BackOption = cancel;
        dialog.FocusIndex = 0;
        PushModal(dialog);
    }

    private void RunShell(Action<IShellService> action, bool external)
    {
        if (_shell is null) return;
        try
        {
            action(_shell);
            if (external) StatusMessage = LeavingNotice;
        }
        catch (ShellException ex)
        {
            ShowMessage("Could not open", [("Reason", ex.Message)], icon: ActionIcon.Error);
        }
        RaiseChanged();
    }

    private void AskArchivePassword(PaneState pane, string archivePath, string? retryMessage)
    {
        var keyboard = new VirtualKeyboard(TextFieldKind.Password, $"Password to open {Path.GetFileName(archivePath)}");
        if (retryMessage is not null) keyboard.SetExternalError(retryMessage);
        KeyboardModal? modal = null;
        modal = new KeyboardModal(keyboard, k =>
        {
            if (k.Length == 0)
            {
                k.Reopen("Enter the password or cancel.");
                return Task.CompletedTask;
            }
            var secret = k.TakeSecret();
            CloseModal(modal!);
            Track(OpenArchiveAsync(pane, archivePath, secret));
            return Task.CompletedTask;
        });
        PushModal(modal);
    }
}
