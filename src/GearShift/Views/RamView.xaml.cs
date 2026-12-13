using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GearShift.ViewModels;

namespace GearShift.Views;

public partial class RamView : UserControl, IPageActions
{
    public RamView() => InitializeComponent();

    private MainViewModel? Vm => DataContext as MainViewModel;

    public void FocusSearch() { }
    public bool ClearFilters() => false;

    public async Task RefreshAsync()
    {
        if (Vm is not { } vm) return;
        vm.RefreshMemory();
        await vm.RefreshTopMemoryAsync();
    }

    private void CleanNow_Click(object sender, RoutedEventArgs e) => Vm?.CleanMemoryNow();

    private void PurgeStandby_Click(object sender, RoutedEventArgs e) => Vm?.PurgeStandbyNow();

    private void Save_Click(object sender, RoutedEventArgs e) => Vm?.SaveSettings();
}
