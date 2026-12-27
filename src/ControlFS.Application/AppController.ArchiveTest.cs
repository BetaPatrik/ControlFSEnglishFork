using ControlFS.Application.Operations;
using ControlFS.Application.State;
using ControlFS.Core.Actions;
using ControlFS.Core.Contracts;
using ControlFS.Core.Models;

namespace ControlFS.Application;

/// <summary>
/// Testar integridade de um compactado: lê todas as entradas e confere tamanho e CRC sem gravar nada. Roda na fila de
/// operações (progresso e cancelamento como uma extração). Não é antivírus.
/// </summary>
public sealed partial class AppController
{
    private readonly Dictionary<int, string> _archiveTests = [];

    internal void BeginArchiveTest(string archivePath) => Track(StartArchiveTestAsync(archivePath));

    private async Task StartArchiveTestAsync(string archivePath)
    {
        if (Browser.Archive?.Info.ArchivePath == archivePath && Browser.ArchivePassword is { } known)
        {
            EnqueueArchiveTest(archivePath, known);
            return;
        }
        bool needsPassword;
        try
        {
            var info = Browser.Archive?.Info.ArchivePath == archivePath
                ? Browser.Archive.Info
                : await _archives.InspectAsync(archivePath, null, Limits, CancellationToken.None);
            needsPassword = info.HasEncryptedEntries;
        }
        catch (ArchiveAccessException ex) when (ex.Kind is OperationErrorKind.PasswordRequired or OperationErrorKind.WrongPassword)
        {
            needsPassword = true;
        }
        catch (ArchiveAccessException ex)
        {
            ShowMessage("Couldn't test archive", [("File", Path.GetFileName(archivePath)), ("Reason", ex.Message)], icon: ActionIcon.Error);
            return;
        }
        if (needsPassword) AskSecretFor(archivePath, null, secret => EnqueueArchiveTest(archivePath, secret));
        else EnqueueArchiveTest(archivePath, null);
    }

    private void EnqueueArchiveTest(string archivePath, string? password)
    {
        var request = new ArchiveTestRequest { ArchivePath = archivePath, Password = password, Limits = Limits };
        var item = Operations.Enqueue($"Test {Path.GetFileName(archivePath)}", OperationKind.TestArchive, async (op, ct) =>
        {
            var progress = Operations.ProgressFor(op);
            return await _archives.TestAsync(request, progress, ct);
        });
        item.RetryAction = () => BeginArchiveTest(archivePath);
        _archiveTests[item.Id] = archivePath;
        StatusMessage = "Integrity test started. Nothing will be written.";
        RaiseChanged();
    }

    private void OnArchiveTestCompleted(OperationItem item, string archivePath, OperationResult result)
    {
        if (result.Error is OperationErrorKind.WrongPassword or OperationErrorKind.PasswordRequired)
        {
            AskSecretFor(archivePath, result.Error == OperationErrorKind.WrongPassword ? "Incorrect password. Try again." : null,
                secret => EnqueueArchiveTest(archivePath, secret));
            return;
        }
        ShowArchiveTestResult(item, archivePath, result);
    }

    private void ShowArchiveTestResult(OperationItem item, string archivePath, OperationResult result)
    {
        var title = result.FinalState switch
        {
            OperationState.Completed => "Integrity: no problems found",
            OperationState.CompletedWithWarnings => "Integrity: problems found",
            OperationState.Cancelled => "Integrity test canceled",
            _ => "Integrity test failed",
        };
        var ok = result.Items.Where(i => i.Outcome == ItemOutcome.Succeeded).ToList();
        var lines = new List<(string, string)> { ("File", Path.GetFileName(archivePath)) };
        void Line(string label, int n)
        {
            if (n > 0) lines.Add((label, n.ToString()));
        }
        Line("Verified by CRC", ok.Count(i => !i.NoChecksum));
        Line("Read without checksum to verify", ok.Count(i => i.NoChecksum));
        Line("Failed", result.Count(ItemOutcome.Failed));
        Line("Not checked", result.Count(ItemOutcome.NotProcessed));
        foreach (var problem in result.Items.Where(i => i.Outcome == ItemOutcome.Failed).Take(6))
            lines.Add(("• " + problem.Name, problem.Message ?? problem.Error.ToString()));

        var dialog = new DialogModal(title, lines)
        {
            Icon = ResultIcon(result.FinalState),
            Message = (result.Message is { } m ? m + " " : string.Empty) +
                "This test checks whether the data can be read and matches its CRC; it is not a virus scan.",
        };
        var close = new DialogOption("Close", DialogOptionKind.Safe, () => CloseModal(dialog), icon: ActionIcon.Close);
        if (item.CanRetry)
            dialog.Options.Add(new DialogOption("Test again", DialogOptionKind.Primary, () =>
            {
                CloseModal(dialog);
                Operations.Retry(item);
            }, icon: ActionIcon.Retry));
        dialog.Options.Add(close);
        dialog.BackOption = close;
        ShowOperationResult(dialog);
    }
}
