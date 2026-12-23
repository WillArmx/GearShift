using System;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Views;

public partial class ShortcutsDialog : Window
{
    public ShortcutsDialog()
    {
        InitializeComponent();
        var version = Assembly.GetEntryAssembly()?.GetName().Version;
        AboutText.Text = L.Tr("Versión {0} · Windows 10 / 11 · Los cambios de registro guardan el estado original antes de escribir.",
            version is null ? "2.6.0" : $"{version.Major}.{version.Minor}.{version.Build}");
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Escape or Key.F1) { Close(); e.Handled = true; }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Arrastrar la tarjeta: la ventana es transparente, así que el arrastre se inicia a mano.
        try { DragMove(); } catch { }
    }
}
