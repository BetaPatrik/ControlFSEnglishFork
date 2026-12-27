using ControlFS.Application.State;
using ControlFS.Core.Actions;
using ControlFS.Core.Models;
using ControlFS.Core.Text;

namespace ControlFS.Application;

/// <summary>
/// Vários compactados marcados, extraídos de uma vez, cada um na sua própria pasta nova (#69). Cada compactado vira uma
/// operação separada na fila (progresso, cancelamento e "tentar de novo" próprios); um resumo único mostra o resultado
/// de cada um quando todos terminam. Conteúdos nunca se misturam: a pasta dedicada nunca reaproveita uma existente.
/// </summary>
public sealed partial class AppController
{
    internal sealed class ExtractionBatch(IReadOnlyList<string> archives, string destination)
    {
        public IReadOnlyList<string> Archives { get; } = archives;
        public string Destination { get; } = destination;
        public Dictionary<string, (OperationState State, string Detail)> Results { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>O resumo já foi mostrado; tentativas posteriores (tentar de novo) seguem como extrações avulsas.</summary>
        public bool Reported { get; set; }
    }

    /// <summary>
    /// Caminhos dos itens marcados que parecem compactados (pela extensão; o formato real é detectado ao iniciar).
    /// Volumes de um mesmo compactado dividido contam uma vez só (qualquer volume abre o conjunto).
    /// </summary>
    private static List<string> MarkedArchives(IEnumerable<FileEntry> marked) =>
        marked.Where(e => e.Kind == EntryKind.File && e.FullPath is not null && ArchiveFormats.HasExtractableExtension(e.Name))
            .Select(e => e.FullPath!)
            .DistinctBy(path => ArchiveFormats.VolumeSetKey(path) ?? path, StringComparer.OrdinalIgnoreCase)
            .ToList();

    internal void BeginBatchExtraction(PaneState pane, IReadOnlyList<string> archives)
    {
        if (pane.Location is not PhysicalLocation here || archives.Count == 0) return;
        var lines = new List<(string, string)>
        {
            ("Destination", here.FullPath),
            ("Folders", "a new folder for each archive (if the name exists, \"(2)\")"),
        };
        foreach (var archive in archives.Take(8))
            lines.Add(("• " + Path.GetFileName(archive), "→ " + ArchiveFormats.StemOf(archive)));
        if (archives.Count > 8) lines.Add(("…", $"{archives.Count - 8} more"));
        lines.Add(("Security", "contents are never mixed; links are blocked; nothing is executed"));

        var dialog = new DialogModal($"Extract {Plural.Of(archives.Count, "archive", "archives")}", lines)
        {
            Message = "Each archive is queued as its own operation. Password-protected archives ask for their password when their turn comes.",
            Icon = ActionIcon.Extract,
        };
        var cancel = new DialogOption("Cancel", DialogOptionKind.Safe, () => CloseModal(dialog), icon: ActionIcon.Cancel);
        dialog.Options.Add(new DialogOption("Extract", DialogOptionKind.Primary, () =>
        {
            CloseModal(dialog);
            pane.List.ClearSelection();
            Track(StartBatchExtractionAsync(new ExtractionBatch(archives, here.FullPath)));
        }, icon: ActionIcon.Extract));
        dialog.Options.Add(cancel);
        dialog.BackOption = cancel;
        PushModal(dialog);
    }

    private async Task StartBatchExtractionAsync(ExtractionBatch batch)
    {
        foreach (var archive in batch.Archives)
        {
            var format = await Task.Run(() => _archives.Detect(archive));
            if (!ArchiveFormats.CanExtract(format))
            {
                RecordBatchResult(batch, archive, OperationState.Failed, "not a supported archive (by content)");
                continue;
            }
            // Sem perguntar senha antes: a fila é serial, então quem precisar de senha pergunta na sua vez (uma de cada vez).
            Enqueue(new ExtractionPlan(archive, batch.Destination, Dedicated: true, Selected: null, BasePath: string.Empty, batch), password: null);
        }
        StatusMessage = $"{Plural.Of(batch.Archives.Count, "extraction", "extractions")} queued, each in its own folder.";
        RaiseChanged();
    }

    private void RecordBatchResult(ExtractionBatch batch, string archive, OperationResult result)
    {
        var folder = result.Destination is { } dest ? " → " + Path.GetFileName(dest) : string.Empty;
        var problems = result.Count(ItemOutcome.Failed) + result.Count(ItemOutcome.Blocked) + result.Count(ItemOutcome.NotProcessed);
        var detail = result.FinalState switch
        {
            OperationState.Completed => $"completed ({Plural.Of(result.Count(ItemOutcome.Succeeded), "file", "files")}){folder}",
            OperationState.CompletedWithWarnings => $"with warnings ({Plural.Of(problems, "problem", "problems")}){folder}",
            OperationState.Cancelled => "canceled" + folder,
            _ => "failed: " + (result.Message ?? result.Error.ToString()),
        };
        RecordBatchResult(batch, archive, result.FinalState, detail);
    }

    private void RecordBatchResult(ExtractionBatch batch, string archive, OperationState state, string detail)
    {
        if (batch.Reported) return;
        batch.Results[archive] = (state, detail);
        if (batch.Results.Count < batch.Archives.Count) return;
        batch.Reported = true;
        ShowBatchResult(batch);
    }

    private void ShowBatchResult(ExtractionBatch batch)
    {
        var allOk = batch.Results.Values.All(r => r.State == OperationState.Completed);
        var lines = new List<(string, string)> { ("Destination", batch.Destination) };
        foreach (var archive in batch.Archives)
            lines.Add((Path.GetFileName(archive), batch.Results[archive].Detail));
        var dialog = new DialogModal($"Extraction of {Plural.Of(batch.Archives.Count, "archive", "archives")} " + (allOk ? "completed" : "had problems"), lines)
        {
            Message = "Details for each archive (and retry) in Menu → Operations.",
            Icon = allOk ? ActionIcon.Success : ActionIcon.Warning,
        };
        var close = new DialogOption("Close", DialogOptionKind.Safe, () => CloseModal(dialog), icon: ActionIcon.Close);
        if (Directory.Exists(batch.Destination))
            dialog.Options.Add(new DialogOption("Open destination folder", DialogOptionKind.Primary, () =>
            {
                CloseModal(dialog);
                Screen = Screen.Browser;
                Track(NavigateAsync(Browser, new PhysicalLocation(batch.Destination), pushHistory: Browser.Location is not null));
            }, icon: ActionIcon.OpenFolder));
        dialog.Options.Add(close);
        dialog.BackOption = close;
        ShowOperationResult(dialog);
    }
}
