using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using GearShift.Services;
using GearShift.ViewModels;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Views;

public partial class LatencyNetworkView : UserControl, IPageActions
{
    public LatencyNetworkView()
    {
        InitializeComponent();
        var maxCore = Math.Max(0, Environment.ProcessorCount - 1);
        IrqCoreBox.Text = Math.Min(2, maxCore).ToString();
        RssBaseCoreBox.Text = Math.Min(2, maxCore).ToString();
        Loaded += async (_, _) =>
        {
            if (DataContext is MainViewModel vm && vm.PciInterruptDevices.Count == 0)
                await vm.RefreshLatencyAndInterruptsAsync();
        };
    }

    public void FocusSearch() { }
    public bool ClearFilters() => false;
    public Task RefreshAsync() => DataContext is MainViewModel vm
        ? vm.RefreshLatencyAndInterruptsAsync()
        : Task.CompletedTask;

    private void PciList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PciList.SelectedItem is PciInterruptDevice dev)
            IrqMsiCheck.IsChecked = dev.MsiSupported;
    }

    private void SubTab_Changed(object sender, RoutedEventArgs e)
    {
        if (PanelDpc is null || PanelIrq is null || PanelRss is null) return;
        PanelDpc.Visibility = TabDpc.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelIrq.Visibility = TabIrq.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        PanelRss.Visibility = TabRss.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SampleDpc_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) vm.RefreshV2TelemetryTick();
    }

    private async void MeasureTimer_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.RunTimerMeasureAsync();
    }

    private async void RefreshIrq_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.RefreshLatencyAndInterruptsAsync();
    }

    private async void AutoOptimizeIrq_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.AutoOptimizePciInterruptsAsync();
    }

    private async void RestoreAllIrq_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.RestoreAllPciInterruptsAsync();
    }

    private async void AutoAlignRss_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm) await vm.AutoAlignAllRssAsync();
    }

    private async void ApplyIrq_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (PciList.SelectedItem is not PciInterruptDevice dev)
        {
            vm.StatusText = L.Tr("Selecciona primero un dispositivo PCIe de la lista.");
            return;
        }
        if (!int.TryParse(IrqCoreBox.Text.Trim(), out var core) || core < 0 || core >= Environment.ProcessorCount)
        {
            vm.StatusText = L.Tr("Indica un núcleo válido entre 0 y {0}.", Environment.ProcessorCount - 1);
            return;
        }
        await vm.ApplyPciInterruptPolicyAsync(dev, IrqMsiCheck.IsChecked == true, 1L << core);
    }

    private async void ResetIrq_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (PciList.SelectedItem is not PciInterruptDevice dev)
        {
            vm.StatusText = L.Tr("Selecciona primero un dispositivo PCIe de la lista.");
            return;
        }
        await vm.ResetPciInterruptPolicyAsync(dev);
    }

    private async void AlignRss_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (RssList.SelectedItem is not NicRssInfo nic)
        {
            vm.StatusText = L.Tr("Selecciona un adaptador de red de la lista.");
            return;
        }
        if (!int.TryParse(RssBaseCoreBox.Text.Trim(), out var baseCore) || baseCore < 0) baseCore = 0;
        if (!int.TryParse(RssQueuesBox.Text.Trim(), out var queues) || queues < 1) queues = 2;
        await vm.AlignNicRssAsync(nic, baseCore, queues);
    }

    private async void ResetRss_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (RssList.SelectedItem is not NicRssInfo nic)
        {
            vm.StatusText = L.Tr("Selecciona un adaptador de red de la lista.");
            return;
        }
        await vm.ResetNicRssAsync(nic);
    }
}
