using System.Threading.Tasks;

namespace GearShift.Views;

/// <summary>
/// Contrato opcional de las páginas para los atajos globales. Una página que no lo implementa
/// simplemente ignora Ctrl+F, Esc o F5.
/// </summary>
public interface IPageActions
{
    /// <summary>Enfoca el buscador de la página si existe.</summary>
    void FocusSearch();

    /// <summary>Limpia el filtro de búsqueda. Devuelve true si había algo que limpiar.</summary>
    bool ClearFilters();

    /// <summary>Vuelve a leer los datos que muestra la página.</summary>
    Task RefreshAsync();
}
