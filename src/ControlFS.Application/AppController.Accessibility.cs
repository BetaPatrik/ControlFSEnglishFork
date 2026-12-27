using ControlFS.Application.State;
using ControlFS.Core.Models;

namespace ControlFS.Application;

/// <summary>O que o Narrador deve dizer: onde o foco lógico está (<see cref="Context"/>) e o item focado nele.</summary>
public sealed record FocusAnnouncement(string Context, string Item);

/// <summary>
/// Leitores de tela: o foco do XAML fica na raiz da janela e o foco lógico vive aqui, então a janela pede, a cada
/// mudança, o texto a anunciar. Estados (marcado, recortado, bloqueado, indisponível) sempre vão por extenso — nada
/// depende só de cor, som ou vibração.
/// </summary>
public sealed partial class AppController
{
    private FocusAnnouncement? _lastAnnouncement;

    /// <summary>Descrição do foco lógico atual (tela, modal, lista, barra de caminho ou abas).</summary>
    public FocusAnnouncement DescribeFocus()
    {
        switch (TopModal)
        {
            case MenuModal menu:
                if (menu.Items.Count == 0) return new($"{menu.Title} menu", "no options");
                var item = menu.Items[Math.Clamp(menu.FocusIndex, 0, menu.Items.Count - 1)];
                var state = (item.IsDestructive ? ", dangerous action" : string.Empty) + (item.IsEnabled ? string.Empty : ", unavailable" + (item.DisabledReason is { } why ? ": " + why : string.Empty));
                var detail = item.Detail is { Length: > 0 } d ? ", " + d : string.Empty;
                // Grade: "ação rápida 2 de 8" (Configurações: "bloco 2 de 8" do grupo); lista: a posição entre os itens da
                // lista (os blocos contam à parte). O rótulo por extenso já diz o valor de um ajuste ("Itens ocultos: escondidos").
                var grid = menu.GridOf(menu.FocusIndex);
                var listBefore = Enumerable.Range(0, menu.FocusIndex).Count(i => !menu.IsQuick(i));
                var spot = grid is not null ? (menu.HasSectionGrids ? "tile " : "quick action ") + Position(menu.FocusIndex - grid.Start, grid.Count)
                    : Position(listBefore, menu.Items.Count - menu.QuickCount);
                if (menu.IsPicker) // "opção 2 de 3, selecionada" (#261)
                    return new($"Choice: {menu.Title}", $"{item.Label}{detail}, option {menu.FocusIndex + 1} of {menu.Items.Count}{(menu.FocusIndex == menu.PickerCurrent ? ", selected" : string.Empty)}");
                return new($"{menu.Title} menu", $"{item.Label}{state}{detail}, {spot}");
            case DialogModal dialog:
                var body = string.Join(" ", dialog.Lines.Select(l => $"{l.Label}: {l.Value}.").Append(dialog.Message ?? string.Empty).Where(t => t.Length > 0));
                var context = Sentence($"{dialog.Title} dialog", body);
                if (dialog.Options.Count == 0) return new(context, string.Empty);
                var option = dialog.Options[Math.Clamp(dialog.FocusIndex, 0, dialog.Options.Count - 1)];
                var toggle = option.Kind == DialogOptionKind.Toggle ? (option.IsChecked ? ", checked" : ", unchecked") : option.IsDestructive ? ", dangerous action" : string.Empty;
                return new(context, $"{option.Label}{toggle}, button {Position(dialog.FocusIndex, dialog.Options.Count)}");
            case KeyboardModal keyboard:
                var kb = keyboard.Keyboard;
                if (kb.FocusedSuggestion is { } suggestion)
                    return new($"Virtual keyboard: {kb.Title}", $"suggestion {suggestion}, {Position(kb.SuggestionIndex ?? 0, kb.Suggestions.Count)}");
                var key = kb.FocusedKey;
                return new($"Virtual keyboard: {kb.Title}", "key " + key.Name + (kb.IsKeyEnabled(key) ? string.Empty : ", unavailable in this field"));
            case PromoModal promo:
                if (promo.CloseFocused) return new(Sentence("More from the team", promo.Cards.Count == 0 ? "No apps from the team right now." : "Other apps from the team."), "Close, button");
                var app = promo.Cards[promo.FocusIndex];
                return new(Sentence($"More from the team: {app.Name}", $"{app.Tagline}. {app.Description}{(app.Platform.Length > 0 ? $" For {app.Platform}." : string.Empty)}"),
                    $"{app.ActionLabel}, opens in browser, {Position(promo.FocusIndex, promo.Cards.Count)}");
            case OnboardingModal onboarding:
                var chosen = onboarding.FocusedOption;
                return new(Sentence($"Welcome, step {onboarding.StepIndex + 1} of {onboarding.StepCount}: {onboarding.StepTitle}", onboarding.StepBody),
                    chosen is null ? string.Empty : $"{chosen.Label}{(chosen.Detail is { Length: > 0 } more ? ", " + more : string.Empty)}, {Position(onboarding.FocusIndex, onboarding.Options.Count)}");
            case MappingWizardModal wizard:
                return new(wizard.Title, wizard.Wizard.Phase == Core.Input.Mapping.MappingPhase.Review
                    ? MappingWizardModal.ReviewOptions[wizard.ReviewFocus]
                    : wizard.Wizard.Current is { } target ? "Press: " + target.Label : string.Empty);
            case { } other:
                return new(other.Title, string.Empty);
        }

        var quick = QuickAccess;
        if (FocusRegion == PaneRegion.QuickAccess && quick.Count > 0)
        {
            var index = Math.Clamp(QuickAccessFocus, 0, quick.Count - 1);
            var item = quick[index];
            return new("Quick access", $"{item.Label}{(IsQuickAccessActive(item) ? ", current location" : string.Empty)}, {Position(index, quick.Count)}");
        }
        if (FocusRegion == PaneRegion.Breadcrumbs && Breadcrumbs is { Count: > 0 } trail)
        {
            var index = Math.Clamp(BreadcrumbFocus, 0, trail.Count - 1);
            var crumb = trail[index];
            var label = crumb.Kind == BreadcrumbKind.Collapsed ? $"{crumb.Hidden.Count} collapsed folders" : crumb.Label;
            return new("Path bar", $"{label}{(crumb.IsCurrent ? ", current folder" : string.Empty)}, {Position(index, trail.Count)}");
        }

        if (Screen == Screen.Home)
        {
            if (Places.Count == 0) return new("Home", "no places");
            var place = Places[Math.Clamp(PlacesFocus, 0, Places.Count - 1)];
            var (primary, secondary) = DescribePlace(place);
            var about = place.IsBlocked ? "blocked: " + place.BlockedReason
                : IsGrid ? primary + (secondary is null ? string.Empty : ", " + secondary)
                : place.Detail ?? EntryText.TypeName(place);
            return new("Home", $"{place.Name}, {about}, {Position(PlacesFocus, Places.Count)}");
        }

        var pane = ActivePane;
        if (pane.Region == PaneRegion.Tabs)
        {
            var tabs = Tabs;
            return new("Tabs", $"Tab {ActiveTab + 1} of {tabs.Count}: {TabLabel(ActiveTab)}");
        }

        // Dois painéis: o contexto diz qual está ativo (trocar de painel com a mesma pasta nos dois também é anunciado).
        var side = Screen != Screen.FolderPicker && DualPaneActive ? PaneName(pane) + ", " : string.Empty;
        var where = side + (Screen == Screen.FolderPicker ? "Choose folder: " : string.Empty) + pane.Location switch
        {
            null => "Loading",
            ArchiveLocation archive => "Archive " + Path.GetFileName(archive.ArchivePath) + (archive.InnerPath.Length > 0 ? ", " + archive.InnerPath : string.Empty),
            SearchLocation => "Search results",
            RecycleBinLocation => "Recycle Bin",
            ThisPcLocation => "This PC",
            PhysicalLocation physical => "Folder " + physical.FullPath,
            { } location => location.DisplayPath,
        };
        var list = pane.List;
        if (pane.IsLoading) return new(where, "loading");
        if (list.Focused is not { } entry) return new(where, pane.ActiveSearch is { IsRunning: true } ? "searching" : "empty");
        return new(where, $"{DescribeEntry(entry)}, {Position(list.FocusIndex, list.Items.Count)}");
    }

    /// <summary>Nome, tipo, tamanho e estados por extenso.</summary>
    private string DescribeEntry(FileEntry entry)
    {
        if (entry.IsBlocked) return $"{entry.Name}, blocked: {entry.BlockedReason}";
        var parts = new List<string> { EntryText.DisplayName(entry), EntryText.TypeName(entry).ToLowerInvariant() };
        if (entry.Size is long size && !entry.IsContainer) parts.Add(EntryText.Size(size));
        if (entry.FoundIn is { } folder) parts.Add("in " + folder);
        if (ActivePane.List.IsSelected(entry)) parts.Add("selected");
        if (IsCut(entry)) parts.Add("cut");
        if (GitState(entry) is { } git) parts.Add(git.ToLowerInvariant());
        if (entry.IsEncrypted) parts.Add("password-protected");
        if (entry.IsHidden) parts.Add("hidden");
        return string.Join(", ", parts);
    }

    private static string Position(int index, int count) => $"{Math.Clamp(index, 0, Math.Max(0, count - 1)) + 1} of {count}";

    /// <summary>
    /// Texto novo para o Narrador desde a última chamada, ou <c>null</c> se nada mudou: o contexto inteiro quando ele
    /// muda (abriu um menu, entrou numa pasta), só o item quando o foco anda dentro do mesmo contexto.
    /// </summary>
    public string? TakeAnnouncement()
    {
        var now = DescribeFocus();
        var previous = _lastAnnouncement;
        _lastAnnouncement = now;
        var tutorial = TakeTutorialAnnouncement(); // passo novo do tutorial (#231) vem antes do foco
        string? focus = previous == now ? null
            : previous is null || previous.Context != now.Context ? Sentence(now.Context, now.Item)
            : now.Item;
        return tutorial is null ? focus : focus is null ? tutorial : Sentence(tutorial, focus);
    }

    /// <summary>Junta duas frases sem pontuação dobrada ("Sair?" + "Cancelar" → "Sair? Cancelar").</summary>
    private static string Sentence(string first, string second) =>
        second.Length == 0 ? first : first.Length > 0 && first[^1] is '.' or '?' or '!' or ':' ? $"{first} {second}" : $"{first}. {second}";
}
