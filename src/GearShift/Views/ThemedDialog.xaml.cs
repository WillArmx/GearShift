using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace GearShift.Views;

/// <summary>
/// Sustituto con el tema de la aplicación para <see cref="MessageBox"/>. Conserva las mismas
/// firmas de Show, de modo que cambiar una llamada solo requiere cambiar el nombre de la clase.
/// El cuadro nativo de Win32 se dibujaba en blanco sobre una interfaz oscura.
/// </summary>
public static class ThemedMessageBox
{
    public static MessageBoxResult Show(string text)
        => Show(text, "GearShift", MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);

    public static MessageBoxResult Show(string text, string caption)
        => Show(text, caption, MessageBoxButton.OK, MessageBoxImage.None, MessageBoxResult.None);

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button)
        => Show(text, caption, button, MessageBoxImage.None, MessageBoxResult.None);

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button, MessageBoxImage icon)
        => Show(text, caption, button, icon, MessageBoxResult.None);

    public static MessageBoxResult Show(string text, string caption, MessageBoxButton button,
        MessageBoxImage icon, MessageBoxResult defaultResult)
    {
        var app = Application.Current;
        if (app is null) return MessageBox.Show(text, caption, button, icon, defaultResult);

        // Los diálogos solo pueden crearse en el hilo de la interfaz.
        if (!app.Dispatcher.CheckAccess())
            return app.Dispatcher.Invoke(() => Show(text, caption, button, icon, defaultResult));

        try
        {
            var dialog = Create(text, caption, button, icon, defaultResult);
            var owner = FindOwner();
            if (owner is not null)
            {
                dialog.Owner = owner;
            }
            else
            {
                dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                dialog.ShowInTaskbar = true;
                dialog.Topmost = true;
            }

            dialog.ShowDialog();
            return dialog.Result;
        }
        catch
        {
            // Si el tema aún no está cargado (arranque, errores graves) se usa el cuadro nativo.
            return MessageBox.Show(text, caption, button, icon, defaultResult);
        }
    }

    internal static ThemedDialog Create(string text, string caption, MessageBoxButton button,
        MessageBoxImage icon, MessageBoxResult defaultResult)
        => new(text, caption, button, icon, defaultResult);

    private static Window? FindOwner()
    {
        var app = Application.Current;
        var candidate = app.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible)
                        ?? app.MainWindow;
        return candidate is { IsVisible: true, WindowState: not WindowState.Minimized } ? candidate : null;
    }
}

public partial class ThemedDialog : Window
{
    private readonly MessageBoxResult _cancelResult;
    private MessageBoxResult _result = MessageBoxResult.None;
    private Button? _defaultButton;

    internal ThemedDialog(string text, string caption, MessageBoxButton buttons,
        MessageBoxImage image, MessageBoxResult defaultResult)
    {
        InitializeComponent();

        Title = caption;
        TitleText.Text = caption;
        MessageText.Text = text;
        AutomationProperties.SetName(this, caption);
        AutomationProperties.SetHelpText(this, text);

        ApplyIcon(image);
        var options = OptionsFor(buttons);
        _cancelResult = options.Any(o => o.result == MessageBoxResult.Cancel) ? MessageBoxResult.Cancel
            : options.Any(o => o.result == MessageBoxResult.No) ? MessageBoxResult.No
            : MessageBoxResult.OK;
        BuildButtons(options, defaultResult);

        Loaded += (_, _) => _defaultButton?.Focus();
    }

    /// <summary>Botón pulsado; si se cierra con Alt+F4 equivale a cancelar.</summary>
    internal MessageBoxResult Result => _result == MessageBoxResult.None ? _cancelResult : _result;

    private static List<(string label, MessageBoxResult result)> OptionsFor(MessageBoxButton buttons) => buttons switch
    {
        MessageBoxButton.OKCancel => new() { (Services.LocalizationService.Tr("Aceptar"), MessageBoxResult.OK), (Services.LocalizationService.Tr("Cancelar"), MessageBoxResult.Cancel) },
        MessageBoxButton.YesNo => new() { (Services.LocalizationService.Tr("Sí"), MessageBoxResult.Yes), (Services.LocalizationService.Tr("No"), MessageBoxResult.No) },
        MessageBoxButton.YesNoCancel => new()
        {
            (Services.LocalizationService.Tr("Sí"), MessageBoxResult.Yes), (Services.LocalizationService.Tr("No"), MessageBoxResult.No), (Services.LocalizationService.Tr("Cancelar"), MessageBoxResult.Cancel)
        },
        _ => new() { (Services.LocalizationService.Tr("Aceptar"), MessageBoxResult.OK) }
    };

    private void BuildButtons(List<(string label, MessageBoxResult result)> options, MessageBoxResult defaultResult)
    {
        var defaultIndex = options.FindIndex(o => o.result == defaultResult);
        if (defaultIndex < 0) defaultIndex = 0;

        for (var i = 0; i < options.Count; i++)
        {
            var (label, result) = options[i];
            var isDefault = i == defaultIndex;
            var button = new Button
            {
                Content = label,
                MinWidth = 96,
                MinHeight = 36,
                Margin = new Thickness(i == 0 ? 0 : 8, 0, 0, 0),
                IsDefault = isDefault,
                IsCancel = result == _cancelResult,
                FontWeight = FontWeights.SemiBold
            };
            // El botón por defecto usa el color de acento; en confirmaciones destructivas
            // el valor por defecto es "No", de modo que Intro nunca ejecuta la acción de riesgo.
            button.SetResourceReference(StyleProperty, isDefault ? "PrimaryButton" : "ToolbarButton");
            AutomationProperties.SetName(button, label);
            button.Click += (_, _) =>
            {
                _result = result;
                DialogResult = true;
            };
            ButtonsPanel.Children.Add(button);
            if (isDefault) _defaultButton = button;
        }
    }

    private void ApplyIcon(MessageBoxImage image)
    {
        var (glyph, brushKey) = image switch
        {
            MessageBoxImage.Warning => ("!", "WarnBrush"),
            MessageBoxImage.Error => ("!", "DangerBrush"),
            MessageBoxImage.Question => ("?", "AccentTextBrush"),
            _ => ("i", "AccentTextBrush")
        };
        IconGlyph.Text = glyph;
        IconGlyph.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        IconTile.SetResourceReference(Border.BorderBrushProperty, brushKey);

        try
        {
            if (image == MessageBoxImage.Warning) System.Media.SystemSounds.Exclamation.Play();
            else if (image == MessageBoxImage.Error) System.Media.SystemSounds.Hand.Play();
        }
        catch { }
    }
}
