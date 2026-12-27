using ControlFS.Application.State;
using ControlFS.Core.Actions;
using ControlFS.Core.Contracts;
using ControlFS.Core.Models;

namespace ControlFS.Application;

/// <summary>
/// Terminal opcional (#76): Norte → "Abrir terminal aqui" abre o Windows Terminal (ou o PowerShell) na pasta atual, depois
/// de um aviso de que ele fica fora da experiência com controle. Nada é executado: o terminal só abre, esperando o usuário.
/// Quem usa controle pode abrir junto o teclado virtual do Windows (o do ControlFS só funciona dentro do ControlFS).
/// </summary>
public sealed partial class AppController
{
    public ITerminalLauncher? Terminal { get; init; }

    private MenuItem? TerminalItem(PaneState pane, string section) => Terminal is null || pane.Location is not PhysicalLocation here ? null
        : new MenuItem("Open terminal here…", () => ConfirmTerminal(here.FullPath),
            Detail: "Windows Terminal (or PowerShell) in this folder. Opens outside ControlFS and does not work with a controller.", Icon: ActionIcon.OpenExternal, Section: section);

    private void ConfirmTerminal(string folder)
    {
        var dialog = new DialogModal("Open terminal in this folder?", [("Folder", folder)])
        {
            Message = "The terminal is a Windows app outside ControlFS: it does not work with a controller and needs a keyboard " +
                "(physical or the Windows on-screen keyboard). Nothing is run: it simply opens in this folder. Return with Alt+Tab or the system button.",
            Icon = ActionIcon.OpenExternal,
        };
        var cancel = new DialogOption("Cancel", DialogOptionKind.Safe, () => CloseModal(dialog), icon: ActionIcon.Cancel);
        dialog.Options.Add(cancel);
        dialog.Options.Add(new DialogOption("Open terminal", DialogOptionKind.Primary, () =>
        {
            CloseModal(dialog);
            LaunchTerminal(folder, withKeyboard: false);
        }, icon: ActionIcon.OpenExternal));
        dialog.Options.Add(new DialogOption("Open terminal and Windows on-screen keyboard", DialogOptionKind.Primary, () =>
        {
            CloseModal(dialog);
            LaunchTerminal(folder, withKeyboard: true);
        }, icon: ActionIcon.Keyboard));
        dialog.BackOption = cancel;
        dialog.FocusIndex = 0;
        PushModal(dialog);
    }

    private void LaunchTerminal(string folder, bool withKeyboard)
    {
        try
        {
            Terminal!.OpenTerminal(folder);
            if (withKeyboard) Terminal.OpenSystemKeyboard();
            SetStatus(LeavingNotice);
        }
        catch (ShellException ex)
        {
            ShowMessage("Could not open terminal", [("Folder", folder)], ex.Message, icon: ActionIcon.Error);
        }
    }
}
