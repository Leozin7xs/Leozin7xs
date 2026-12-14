using System.Collections.ObjectModel;
using System.Windows.Input;
using WPSupportTools.App.ViewModels;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Modules.Technician;

namespace WPSupportTools.App.Technician;

/// <summary>Uma linha da lista: o app, se está marcado e como foi a remoção.</summary>
public sealed class AppRow(InstalledApp app, bool isChecked) : ObservableObject
{
    private bool _isChecked = isChecked;
    private string _result = "";
    private bool _failed;
    private bool _removed;

    public InstalledApp App { get; } = app;

    public string Name => App.Name;

    /// <summary>"Programa · McAfee, LLC · abre a janela do desinstalador"</summary>
    public string Detail => string.Join(" · ", new[]
    {
        App.KindText,
        App.Publisher,
        App.IsSilent ? null : "abre a janela do desinstalador",
    }.Where(p => !string.IsNullOrWhiteSpace(p)));

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Resultado da remoção ("Removido.", motivo da falha...).</summary>
    public string Result
    {
        get => _result;
        private set => SetProperty(ref _result, value);
    }

    public bool Failed
    {
        get => _failed;
        private set => SetProperty(ref _failed, value);
    }

    /// <summary>Já saiu: não dá mais para marcar.</summary>
    public bool Removed
    {
        get => _removed;
        private set
        {
            if (SetProperty(ref _removed, value))
                OnPropertyChanged(nameof(CanCheck));
        }
    }

    public bool CanCheck => !Removed;

    internal void Show(string text) => Result = text;

    internal void Show(AppRemoval removal)
    {
        Result = removal.Message;
        Failed = removal.Outcome != RemovalOutcome.Removed;
        if (removal.Outcome == RemovalOutcome.Removed)
        {
            Removed = true;
            IsChecked = false;
        }
    }
}

/// <summary>
/// Remover apps: lixo conhecido já vem marcado, o resto o técnico marca. Sistema, drivers, impressão e os programas
/// da WP nem aparecem.
/// </summary>
public sealed class AppCleanupViewModel : ObservableObject
{
    private readonly AppCleanup _cleanup;
    private readonly Func<string, bool> _confirm;
    private CancellationTokenSource? _cancel;
    private bool _isBusy;
    private bool _hasList;
    private string _status = "Clique em \"Procurar apps\". Nada é removido sem você confirmar.";
    private string _protectedText = "";

    /// <param name="confirm">Pergunta ao técnico antes de remover (true = pode remover).</param>
    public AppCleanupViewModel(IAppInventory inventory, IAppLog log, Func<string, bool> confirm)
    {
        _cleanup = new AppCleanup(inventory, log);
        _confirm = confirm;
        ReadCommand = new RelayCommand(() => _ = ReadAsync(), () => !IsBusy);
        RemoveCommand = new RelayCommand(() => _ = RemoveAsync(), () => !IsBusy && Checked().Count > 0);
        StopCommand = new RelayCommand(() => _cancel?.Cancel(), () => IsBusy);
    }

    public ObservableCollection<AppRow> Junk { get; } = [];
    public ObservableCollection<AppRow> Other { get; } = [];

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public bool IsIdle => !IsBusy;

    public bool HasList
    {
        get => _hasList;
        private set
        {
            if (SetProperty(ref _hasList, value))
                OnPropertyChanged(nameof(ReadText));
        }
    }

    public string ReadText => HasList ? "Procurar de novo" : "Procurar apps";

    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>"38 apps do sistema, de drivers, de impressão e da WP ficam fora da lista."</summary>
    public string ProtectedText
    {
        get => _protectedText;
        private set => SetProperty(ref _protectedText, value);
    }

    public bool HasJunk => Junk.Count > 0;
    public bool HasOther => Other.Count > 0;

    public ICommand ReadCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand StopCommand { get; }

    public void Stop() => _cancel?.Cancel();

    private List<AppRow> Checked() => Junk.Concat(Other).Where(r => r.IsChecked && !r.Removed).ToList();

    internal async Task ReadAsync()
    {
        if (IsBusy)
            return;

        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        IsBusy = true;
        Status = "Procurando o que está instalado...";
        try
        {
            var list = await _cleanup.ReadAsync(cancel.Token);
            Fill(Junk, list.Junk, isChecked: true);
            Fill(Other, list.Other, isChecked: false);
            ProtectedText = $"{list.ProtectedCount} app(s) do sistema, de drivers, de impressão e da WP ficam fora da lista.";
            HasList = true;
            Status = list.Junk.Count == 0
                ? "Nenhum lixo conhecido neste PC. Marque nos outros o que quiser remover."
                : $"{list.Junk.Count} lixo(s) conhecido(s) já marcado(s). Confira e marque nos outros o que mais quiser remover.";
        }
        catch (OperationCanceledException)
        {
            Status = "Procura cancelada.";
        }
        catch (Exception ex)
        {
            Status = $"Não foi possível ler os apps instalados: {ex.Message}";
        }
        finally
        {
            _cancel = null;
            IsBusy = false;
        }
    }

    internal async Task RemoveAsync()
    {
        var rows = Checked();
        if (IsBusy || rows.Count == 0)
            return;

        var windows = rows.Count(r => !r.App.IsSilent);
        var question = $"Remover {rows.Count} app(s) deste computador?\n\nNão dá para desfazer por aqui: para voltar, " +
                       "é preciso instalar de novo." +
                       (windows > 0 ? $"\n\n{windows} deles abrem a janela do próprio desinstalador: termine nela para seguir para o próximo." : "");
        if (!_confirm(question))
            return;

        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        IsBusy = true;
        var done = 0;
        try
        {
            foreach (var row in rows)
            {
                cancel.Token.ThrowIfCancellationRequested();
                Status = $"Removendo {done + 1} de {rows.Count}: {row.Name}...";
                row.Show(row.App.IsSilent ? "Removendo..." : "Termine na janela do desinstalador...");
                row.Show(await _cleanup.RemoveAsync(row.App, cancel.Token));
                done++;
            }
            Status = Summary(rows);
        }
        catch (OperationCanceledException)
        {
            foreach (var row in rows.Where(r => r.Result is "Removendo..." or "Termine na janela do desinstalador..."))
                row.Show("Parado antes de terminar.");
            Status = $"Parado. {Summary(rows)}";
        }
        finally
        {
            _cancel = null;
            IsBusy = false;
        }
    }

    private static string Summary(List<AppRow> rows)
    {
        var removed = rows.Count(r => r.Removed);
        var left = rows.Count(r => !r.Removed && r.Result.Length > 0 && r.Failed);
        return left == 0 ? $"{removed} app(s) removido(s)." : $"{removed} removido(s); {left} com problema, veja o motivo ao lado de cada um.";
    }

    private void Fill(ObservableCollection<AppRow> rows, IReadOnlyList<InstalledApp> apps, bool isChecked)
    {
        rows.Clear();
        foreach (var app in apps)
            rows.Add(new AppRow(app, isChecked));
        OnPropertyChanged(nameof(HasJunk));
        OnPropertyChanged(nameof(HasOther));
        CommandManager.InvalidateRequerySuggested();
    }
}
