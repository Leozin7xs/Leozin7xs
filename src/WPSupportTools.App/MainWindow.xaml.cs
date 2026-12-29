using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using WPSupportTools.App.Themes;
using WPSupportTools.App.ViewModels;
using WPSupportTools.Core;

namespace WPSupportTools.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = _viewModel = viewModel;
        viewModel.RequestClose += (_, _) => Close();
        MaxHeight = Math.Max(MinHeight, SystemParameters.WorkArea.Height);   // telas pequenas ou com zoom: o conteúdo rola
        SourceInitialized += (_, _) => AppTheme.PaintTitleBar(this);
        PreviewMouseMove += (_, _) => viewModel.LastInput = DateTime.Now;
        PreviewKeyDown += (_, _) => viewModel.LastInput = DateTime.Now;

        // Na tela da licença, o cursor já fica no campo para digitar.
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CurrentScreen))
            {
                CardScroll.ScrollToTop();
                if (viewModel.CurrentScreen == Screen.Input)
                    Dispatcher.BeginInvoke(() => InputBox.Focus(), DispatcherPriority.Input);
            }
            // A lista de etapas acompanha a que está rodando (instalações têm mais etapas do que cabem na tela).
            else if (e.PropertyName == nameof(MainViewModel.StepNumber) && viewModel.StepNumber > 0)
            {
                Dispatcher.BeginInvoke(() => (StepList.ItemContainerGenerator.ContainerFromIndex(viewModel.StepNumber - 1) as FrameworkElement)?.BringIntoView(),
                    DispatcherPriority.Background);
            }
        };
    }

    private void OnMenuItemClick(object sender, RoutedEventArgs e) => MoreMenu.IsOpen = false;

    protected override void OnClosing(CancelEventArgs e)
    {
        // Interromper a manutenção no meio poderia deixar o serviço de impressão parado.
        if (_viewModel.IsBusy)
        {
            e.Cancel = true;
            MessageBox.Show(this, "Aguarde a conclusão da manutenção antes de fechar.", AppInfo.Name,
                MessageBoxButton.OK, MessageBoxImage.Information);
        }

        base.OnClosing(e);
    }
}
