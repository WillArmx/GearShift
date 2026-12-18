using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GearShift.ViewModels;

namespace GearShift.Views;

public partial class GameEngineView : UserControl
{
    public GameEngineView()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void AddProfile_Click(object sender, RoutedEventArgs e) => AddFromBox();

    private void NewProfileBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        AddFromBox();
        e.Handled = true;
    }

    private void AddFromBox()
    {
        if (Vm is not { } vm) return;
        vm.AddGameProfile(NewProfileBox.Text);
        NewProfileBox.Focus();
    }

    private void RemoveProfile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: MainViewModel.GameProfileItem item } && Vm is { } vm)
            vm.RemoveGameProfile(item);
    }
}
