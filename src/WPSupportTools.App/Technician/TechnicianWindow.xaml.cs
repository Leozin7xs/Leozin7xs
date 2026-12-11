using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WPSupportTools.Core.Modules.Technician;

namespace WPSupportTools.App.Technician;

public partial class TechnicianWindow : Window
{
    private readonly TechnicianViewModel _viewModel;

    public TechnicianWindow(TechnicianViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        Closed += (_, _) => viewModel.Stop();
    }

    private void OnRowActivated(object sender, MouseButtonEventArgs e) => Activate((sender as ListBoxItem)?.DataContext);

    private void OnRowKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
            return;
        Activate((sender as ListBoxItem)?.DataContext);
        e.Handled = true;
    }

    /// <summary>Pasta: abre no mapa. Arquivo: mostra no Explorador.</summary>
    private void Activate(object? item)
    {
        if (item is not DiskEntry entry)
            return;
        var command = entry.CanEnter ? _viewModel.EnterCommand : _viewModel.RevealCommand;
        if (command.CanExecute(entry))
            command.Execute(entry);
    }
}
