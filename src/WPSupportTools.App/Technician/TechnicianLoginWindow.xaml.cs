using System.Windows;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Modules.Technician;

namespace WPSupportTools.App.Technician;

/// <summary>Pede a senha antes de abrir a Área do técnico. A senha digitada nunca vai para o log.</summary>
public partial class TechnicianLoginWindow : Window
{
    private static readonly TimeSpan WrongPasswordDelay = TimeSpan.FromSeconds(2);

    private readonly TechnicianPassword _password;
    private readonly IAppLog _log;

    public TechnicianLoginWindow(TechnicianPassword password, IAppLog log)
    {
        InitializeComponent();
        _password = password;
        _log = log;
        Loaded += (_, _) => Password.Focus();
    }

    /// <summary>A senha certa foi digitada.</summary>
    public bool IsAllowed { get; private set; }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private async void OnEnter(object sender, RoutedEventArgs e)
    {
        var typed = Password.Password;
        if (typed.Length == 0)
        {
            Message.Text = "Digite a senha.";
            return;
        }

        Enter.IsEnabled = Password.IsEnabled = false;
        Message.Text = "";
        if (await Task.Run(() => _password.Check(typed)))
        {
            IsAllowed = true;
            Close();
            return;
        }

        _log.Write(LogLevel.Warning, $"Área do técnico: senha errada ({_password.FailedAttempts} de {TechnicianPassword.MaxAttempts}).");
        Password.Clear();
        if (_password.IsLocked)
        {
            Message.Text = "Muitas tentativas. Feche esta janela e fale com o suporte de TI.";
            return;
        }

        await Task.Delay(WrongPasswordDelay);
        Message.Text = "Senha errada. Tente de novo.";
        Enter.IsEnabled = Password.IsEnabled = true;
        Password.Focus();
    }
}
