using ControlFS.Application.State;
using ControlFS.Core.Actions;

namespace ControlFS.Application;

/// <summary>
/// Filtros da busca (#47): Norte nos resultados abre os filtros; Sul liga/desliga um tipo ou abre o seletor do tamanho/data, e o
/// menu continua aberto no mesmo item. Os filtros valem para a sessão (também nas próximas buscas) e são aplicados aos
/// resultados já encontrados, sem refazer a busca.
/// </summary>
public sealed partial class AppController
{
    /// <summary>Filtros da sessão: aplicados a toda busca nova até serem limpos.</summary>
    public SearchFilter SearchFilter { get; private set; } = SearchFilter.None;

    private void ShowSearchFilters(PaneState pane, SearchState search, int focus = 0)
    {
        var filter = SearchFilter;
        var items = new List<MenuItem>();
        foreach (var type in SearchFilter.AllTypes)
        {
            var on = (filter.Types & type) != 0;
            var index = items.Count;
            items.Add(new MenuItem(SearchFilter.TypeName(type) + (on ? " ✓" : string.Empty),
                () => ApplySearchFilter(pane, search, filter with { Types = filter.Types ^ type }, index),
                Detail: on ? "Filtering by this type" : null, Icon: ActionIcon.Filter, Section: "Type"));
        }
        MenuModal? filters = null;
        // Tamanho e data têm várias faixas escondidas: abrem o seletor (#261). O menu de filtros fica por baixo e, ao escolher, é
        // substituído por outro com o valor novo (Voltar no seletor volta a ele sem mudar nada).
        var sizeIndex = items.Count;
        items.Add(ChoiceRow("Size", filter.Size, SearchSizeChoices, size =>
        {
            if (filters is not null) CloseModal(filters);
            ApplySearchFilter(pane, search, filter with { Size = size }, sizeIndex);
        }, ActionIcon.Sort, section: "Size and date", detail: "Size range of results.", context: "Filters"));
        var dateIndex = items.Count;
        items.Add(ChoiceRow("Modified", filter.Date, SearchDateChoices, date =>
        {
            if (filters is not null) CloseModal(filters);
            ApplySearchFilter(pane, search, filter with { Date = date }, dateIndex);
        }, ActionIcon.Recent, section: "Size and date", detail: "Last modified period.", context: "Filters"));
        var clearIndex = items.Count;
        items.Add(new MenuItem("Clear filters", () => ApplySearchFilter(pane, search, SearchFilter.None, clearIndex),
            filter.IsActive ? null : "No active filter.", Icon: ActionIcon.ClearFilter, Section: "Search"));
        items.Add(new MenuItem("More search actions…", () => ShowSearchMenu(pane, search), Detail: "Show in folder, new search, subfolders, properties.", Icon: ActionIcon.Search, Section: "Search"));
        var visible = search.VisibleResults().Count();
        filters = new MenuModal($"Filters ({visible} of {search.ResultCount})", items) { Icon = ActionIcon.Filter, FocusIndex = Math.Clamp(focus, 0, items.Count - 1) };
        PushModal(filters);
    }

    /// <summary>Guarda o filtro na sessão e refiltra os resultados guardados (a busca em andamento continua).</summary>
    private void ApplySearchFilter(PaneState pane, SearchState search, SearchFilter filter, int reopenAt)
    {
        SearchFilter = filter;
        search.Filter = filter;
        if (pane.ActiveSearch == search) pane.List.SetItems(search.VisibleResults(), pane.List.FocusedId);
        ShowSearchFilters(pane, search, reopenAt);
    }

    private static IReadOnlyList<Choice<SearchSizeFilter>> SearchSizeChoices { get; } =
        [.. Enum.GetValues<SearchSizeFilter>().Select(v => new Choice<SearchSizeFilter>(v, SearchFilter.SizeName(v)))];

    private static IReadOnlyList<Choice<SearchDateFilter>> SearchDateChoices { get; } =
        [.. Enum.GetValues<SearchDateFilter>().Select(v => new Choice<SearchDateFilter>(v, SearchFilter.DateName(v)))];
}
