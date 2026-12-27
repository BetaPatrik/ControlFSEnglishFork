using ControlFS.Application.State;
using ControlFS.Core.Actions;
using ControlFS.Core.Models;

namespace ControlFS.Application;

/// <summary>Uma alternativa de um valor com várias opções (#261): o valor, o texto e, opcionalmente, uma linha que explica.</summary>
public sealed record Choice<T>(T Value, string Label, string? Description = null, string? DisabledReason = null);

/// <summary>
/// Seletor de opções (#261): um padrão só para todo valor que tem várias alternativas escondidas (formato e compressão de
/// Compactar, tema, cor, ordenação, legendas… em Configurações). Quem monta um menu ou diálogo declara
/// <c>ChoiceRow(rótulo, atual, alternativas, aplicar)</c> (menu) ou <c>ChoiceOption(…)</c> (diálogo); ativar a linha abre um
/// menu com TODAS as alternativas, a atual marcada (ícone e texto), e escolher aplica e volta ao modal anterior, que fica como
/// estava (estado e foco), enquanto Voltar volta sem mudar nada. Alternar simples (ligado/desligado) e ações diretas continuam
/// de um toque: só vale um seletor quando é preciso ver as alternativas. Uma alternativa nova é uma <see cref="Choice{T}"/> a
/// mais na lista de quem declara a linha.
/// </summary>
public sealed partial class AppController
{
    /// <summary>
    /// Linha de menu que abre o seletor. O rótulo por extenso é "rótulo: atual"; num bloco de Configurações
    /// (<paramref name="placement"/> = Quick) o bloco mostra <paramref name="shortLabel"/> e o valor atual.
    /// <paramref name="keepOpen"/>: o menu continua aberto, com o valor novo, quando o seletor volta (Configurações).
    /// </summary>
    internal MenuItem ChoiceRow<T>(string label, T current, IReadOnlyList<Choice<T>> choices, Action<T> onPick, ActionIcon icon,
        string? section = null, string? detail = null, string? disabledReason = null, MenuPlacement placement = MenuPlacement.List,
        string? shortLabel = null, bool keepOpen = true, string? context = null)
    {
        var shown = CurrentLabel(current, choices);
        return new MenuItem($"{label}: {shown}", () => ShowChoicePicker(label, current, choices, onPick, icon, context), disabledReason, detail, icon, section,
            placement, shortLabel, keepOpen, Value: shown);
    }

    /// <summary>
    /// Opção de diálogo que abre o seletor (Compactar: Formato, Compressão). <paramref name="current"/> é lido quando o seletor abre e
    /// depois de aplicar, então o rótulo da opção acompanha o valor; os outros textos do diálogo se atualizam em <paramref name="onPick"/>.
    /// </summary>
    internal DialogOption ChoiceOption<T>(string label, Func<T> current, IReadOnlyList<Choice<T>> choices, Action<T> onPick, ActionIcon icon, string? context = null)
    {
        DialogOption? option = null;
        option = new DialogOption($"{label}: {CurrentLabel(current(), choices)}", DialogOptionKind.Primary, () => ShowChoicePicker(label, current(), choices, value =>
        {
            onPick(value);
            option!.Label = $"{label}: {CurrentLabel(current(), choices)}";
        }, icon, context), icon);
        return option;
    }

    /// <summary>O texto de <paramref name="current"/> na lista (ou o próprio valor, se a lista não o tiver).</summary>
    private static string CurrentLabel<T>(T current, IReadOnlyList<Choice<T>> choices) =>
        choices.FirstOrDefault(c => EqualityComparer<T>.Default.Equals(c.Value, current))?.Label ?? current?.ToString() ?? string.Empty;

    /// <summary>
    /// Abre o seletor sobre o modal atual, com o foco na alternativa atual. Escolher (mesmo a atual) fecha o seletor, aplica e
    /// atualiza o menu de baixo se ele for de ajustes; Voltar fecha sem aplicar. O modal de baixo nunca é refeito: seu foco e
    /// seu estado ficam como estavam.
    /// </summary>
    internal void ShowChoicePicker<T>(string label, T current, IReadOnlyList<Choice<T>> choices, Action<T> onPick, ActionIcon icon, string? context = null)
    {
        var index = Math.Max(0, choices.ToList().FindIndex(c => EqualityComparer<T>.Default.Equals(c.Value, current)));
        var items = choices.Select((choice, i) => new MenuItem(choice.Label, () => ApplyChoice(choice.Value, onPick),
            choice.DisabledReason, choice.Description, i == index ? ActionIcon.RadioOn : ActionIcon.RadioOff, Value: i == index ? "current" : null)).ToList();
        PushModal(new MenuModal(label, items) { Icon = icon, Subtitle = context, PickerCurrent = index, FocusIndex = index });
    }

    private void ApplyChoice<T>(T value, Action<T> onPick)
    {
        onPick(value); // o seletor já foi fechado (Confirmar em menu fecha antes de executar)
        if (TopModal is MenuModal { Reload: not null } settings) settings.Refresh();
        RaiseChanged();
    }

    // ---------- Alternativas dos ajustes ----------

    private static IReadOnlyList<Choice<Core.Contracts.ViewMode>> ViewChoices { get; } =
    [
        new(Core.Contracts.ViewMode.List, "list", "Rows with name, type, size, and date; details pane on the side."),
        new(Core.Contracts.ViewMode.Grid, "grid", "Cards with large icons, easy to see from a distance (also R3 or Ctrl+G)."),
    ];

    private static IReadOnlyList<Choice<Core.Contracts.ListDensity>> DensityChoices { get; } =
    [
        new(Core.Contracts.ListDensity.Comfortable, "comfortable", "Two lines per item, great for TV."),
        new(Core.Contracts.ListDensity.Compact, "compact", "One line with type, size, and date; smaller cards in grid view."),
    ];

    private static IReadOnlyList<Choice<Core.Appearance.ThemeMode>> ThemeChoices { get; } =
    [
        new(Core.Appearance.ThemeMode.System, "automatic", "Follows Windows app mode (Settings → Personalization → Colors)."),
        new(Core.Appearance.ThemeMode.Dark, "dark"),
        new(Core.Appearance.ThemeMode.Light, "light"),
    ];

    private static IReadOnlyList<Choice<Core.Appearance.AccentColor>> AccentChoices { get; } =
        [.. Enum.GetValues<Core.Appearance.AccentColor>().Select(a => new Choice<Core.Appearance.AccentColor>(a, AccentName(a)))];

    private static IReadOnlyList<Choice<SortField>> SortChoices { get; } =
    [
        new(SortField.Name, "name", "Alphabetical order, with numbers sorted numerically."),
        new(SortField.Type, "type", "Groups by file type."),
        new(SortField.Size, "size", "Smallest to largest (or reversed, in Order)."),
        new(SortField.Modified, "date", "By date modified."),
    ];

    private static IReadOnlyList<Choice<ConfirmBackConvention>> ConventionChoices { get; } =
    [
        new(ConfirmBackConvention.SouthConfirms, "bottom button", "Confirm on the bottom button (A on Xbox, Cross on PlayStation) and back on the right button."),
        new(ConfirmBackConvention.EastConfirms, "right button", "Confirm on the right button (B on Xbox, Circle on PlayStation) and back on the bottom button."),
    ];

    private static IReadOnlyList<Choice<ButtonLabelStyle>> LabelStyleChoices { get; } =
    [
        new(ButtonLabelStyle.Automatic, "automatic", "Symbols follow the controller in use."),
        new(ButtonLabelStyle.Xbox, "Xbox", "Colored A, B, X, and Y."),
        new(ButtonLabelStyle.PlayStation, "PlayStation", "Cross, Circle, Square, and Triangle."),
        new(ButtonLabelStyle.Nintendo, "Nintendo", "A, B, X, and Y by button position."),
        new(ButtonLabelStyle.Generic, "generic", "Dots, without any manufacturer letters."),
    ];

    private static IReadOnlyList<Choice<bool>> SmoothnessChoices { get; } =
    [
        new(true, "maximum", "Polls the controller ~125 times per second, enough for 120 Hz displays."),
        new(false, "battery saver", "Polls the controller less often: saves battery on handhelds."),
    ];

    private static IReadOnlyList<Choice<int>> SoundChoices { get; } =
    [
        new(0, "off", "No sounds: controls are visual only."),
        new(25, "low", "Subtle ticks when moving, confirming, going back, and selecting."),
        new(50, "medium", "Subtle ticks when moving, confirming, going back, and selecting."),
        new(75, "high", "Subtle ticks when moving, confirming, going back, and selecting."),
        new(100, "maximum", "Loudest tick volume (still short and soft)."),
    ];

    /// <summary>A alternativa da lista mais próxima do volume salvo (o seletor marca uma delas).</summary>
    private static int NearestSoundChoice(int volume) => SoundChoices.Select(c => c.Value).MinBy(v => Math.Abs(v - volume));

    private void SetView(Core.Contracts.ViewMode view)
    {
        if (Settings.View == view) return;
        ToggleView(); // duas exibições: a mesma troca (preferência salva e mensagem)
    }

    private void SetDensity(Core.Contracts.ListDensity density)
    {
        if (Settings.Density == density) return;
        ToggleDensity();
    }

    private void SetTheme(Core.Appearance.ThemeMode mode)
    {
        if (Settings.Theme == mode) return;
        UpdateSettings(s => s with { Theme = mode });
        StatusMessage = $"Theme: {ThemeName(mode)}.";
    }

    private void SetAccent(Core.Appearance.AccentColor accent)
    {
        if (Settings.Accent == accent) return;
        UpdateSettings(s => s with { Accent = accent });
        StatusMessage = $"Accent color: {AccentName(accent)}.";
    }
}
