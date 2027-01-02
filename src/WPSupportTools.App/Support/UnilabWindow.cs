using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using WPSupportTools.Core.Modules.Unilab;
using WPSupportTools.Core.Platform;

namespace WPSupportTools.App.Support;

/// <summary>
/// Os botões e campos da tela do UniLab são achados pelo nome interno deles, que é o mesmo na 0.1.58 e na 2.0.0. Só mexe na
/// barra lateral e em Ajustes; nunca lê o sistema (onde estão os pacientes).
/// </summary>
internal sealed class UnilabWindow : IUnilabScreen
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(8);

    public Task<string?> RestartPrintingAsync(CancellationToken cancellationToken) => RunAsync(async window =>
    {
        // 2.0.0: o botão abre um aviso com "Parar impressão" ou "Ligar impressão". 0.1.58: o próprio botão liga e desliga.
        var rail = await window.FindAsync("tsprint-btn");
        Click(rail);
        if (await window.TryFindAsync("tsprint-action-btn", TimeSpan.FromSeconds(2)) is { } action)
        {
            try
            {
                if (IsStop(action.Current.Name))
                {
                    Click(action);
                    await window.UntilAsync(() => !IsStop(window.Find("tsprint-action-btn")?.Current.Name), "a impressão não desligou");
                }
                if (window.Find("tsprint-action-btn") is not { } start || !start.Current.Name.Contains("Ligar", StringComparison.OrdinalIgnoreCase))
                    throw new ScreenException("o UniLab não mostrou o botão de ligar");
                Click(start);
                await window.UntilAsync(() => IsStop(window.Find("tsprint-action-btn")?.Current.Name), "a impressão não ligou");
            }
            finally
            {
                if (window.Find("tsprint-close-btn") is { } close)
                    Click(close);
            }
            return;
        }

        await window.UntilAsync(() => window.Find("tsprint-btn") is { Current.IsEnabled: true }, "o botão da impressora não respondeu");
        // O primeiro clique já inverteu: se agora está desligada, liga.
        if (!IsStop(window.Find("tsprint-btn")!.Current.Name))
            Click(window.Find("tsprint-btn")!);
        await window.UntilAsync(() => IsStop(window.Find("tsprint-btn")?.Current.Name), "a impressão não ligou");
    }, cancellationToken);

    public Task<string?> ApplyAsync(UnilabConnection? connection, IReadOnlyList<UnilabCloud.PrinterRule> rules, CancellationToken cancellationToken) =>
        RunAsync(async window =>
        {
            Click(await window.FindAsync("settings-btn"));
            var saved = false;
            try
            {
                await window.FindAsync("save-btn");
                if (connection is not null)
                {
                    await window.OpenSectionAsync("Conexão", "Conexao", "tsprint-sub-conexao", "tsprint-codadm");
                    Check(await window.FindAsync("tsprint-enabled"));
                    Type(await window.FindAsync("tsprint-base-url"), connection.BaseUrl);
                    Type(await window.FindAsync("tsprint-codadm"), connection.AdminCode);
                    Type(await window.FindAsync("tsprint-rdp-user"), connection.RdpUser);
                    Type(await window.FindAsync("tsprint-password"), connection.Password);
                }
                if (rules.Count > 0)
                    await window.OpenSectionAsync("Impressão", "Impressao", "tsprint-sub-impressao", "add-pdf-rule-btn");
                foreach (var rule in rules)
                    await ApplyRuleAsync(window, rule);

                Click(window.Find("save-btn") ?? throw new ScreenException("o botão Salvar sumiu"));
                await window.UntilAsync(() => window.Find("save-btn") is null, "o UniLab não aceitou salvar");
                saved = true;
            }
            finally
            {
                if (!saved)
                {
                    // Com a regra aberta, o botão de trás só aparece depois que ela fecha.
                    if (window.Find("cancel-rule-btn") is { } rule)
                        Click(rule);
                    if (await window.TryFindAsync("cancel-settings-btn", TimeSpan.FromSeconds(3)) is { } settings)
                        Click(settings);
                }
            }
        }, cancellationToken);

    private static async Task ApplyRuleAsync(Screen window, UnilabCloud.PrinterRule rule)
    {
        // As linhas não têm nome interno: abre uma por uma até achar a pasta. Editar e cancelar não muda nada.
        var editors = window.EditButtons();
        var found = false;
        foreach (var index in Enumerable.Range(0, editors.Count))
        {
            Click(window.EditButtons()[index]);
            await window.FindAsync("save-rule-btn");
            if (window.Find("rule-pdf-folder") is { } folder && string.Equals(TextOf(folder), rule.Folder, StringComparison.OrdinalIgnoreCase))
            {
                found = true;
                break;
            }
            Click(await window.FindAsync("cancel-rule-btn"));
            await window.UntilAsync(() => window.Find("save-rule-btn") is null, "a regra não fechou");
        }
        if (!found)
        {
            Click(await window.FindAsync("add-pdf-rule-btn"));
            Type(await window.FindAsync("rule-pdf-folder"), rule.Folder);
        }

        if (rule.PrinterName is { } printer)
            await window.ChooseAsync("rule-pdf-printer", printer);
        await window.ChooseAsync("rule-pdf-download", rule.PrinterName is null ? "Nao" : "Sim");
        await window.ChooseAsync("rule-pdf-print", rule.PrinterName is not null && rule.Print ? "Sim" : "Nao");
        Click(await window.FindAsync("save-rule-btn"));
        await window.UntilAsync(() => window.Find("save-rule-btn") is null, "a regra não foi aceita");
    }

    /// <summary>"Parar impressão" (2.0.0) ou "Parar TSPrint" (0.1.58): a impressão está ligada.</summary>
    private static bool IsStop(string? name) =>
        name is not null && (name.Contains("Parar", StringComparison.OrdinalIgnoreCase) || name.StartsWith("TSPrint com erro", StringComparison.OrdinalIgnoreCase));

    private static async Task<string?> RunAsync(Func<Screen, Task> use, CancellationToken cancellationToken)
    {
        try
        {
            if (Screen.Open(cancellationToken) is not { } window)
                return "a janela do UniLab não foi encontrada";
            await use(window);
            return null;
        }
        catch (Exception ex) when (ex is ScreenException or ElementNotAvailableException or ElementNotEnabledException or InvalidOperationException
                                       or COMException or TimeoutException or ArgumentException)
        {
            return ex is ScreenException ? ex.Message : $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    private static void Click(AutomationElement element) => ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    private static string TextOf(AutomationElement element) => ((ValuePattern)element.GetCurrentPattern(ValuePattern.Pattern)).Current.Value.Trim();

    private static void Type(AutomationElement element, string value) => ((ValuePattern)element.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);

    private static void Check(AutomationElement element)
    {
        var box = (TogglePattern)element.GetCurrentPattern(TogglePattern.Pattern);
        if (box.Current.ToggleState != ToggleState.On)
            box.Toggle();
    }

    private sealed class ScreenException(string message) : Exception(message);

    private sealed class Screen(AutomationElement root, CancellationToken cancellationToken)
    {
        public static Screen? Open(CancellationToken cancellationToken)
        {
            foreach (var process in Process.GetProcessesByName(UnilabCloud.ProcessName))
            {
                using (process)
                {
                    if (process.SessionId != Process.GetCurrentProcess().SessionId || process.MainWindowHandle == 0)
                        continue;
                    if (string.Equals(process.MainModule?.FileName, UnilabCloud.Executable, StringComparison.OrdinalIgnoreCase))
                        return new Screen(AutomationElement.FromHandle(process.MainWindowHandle), cancellationToken);
                }
            }
            return null;
        }

        public AutomationElement? Find(string id) =>
            root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));

        public async Task<AutomationElement> FindAsync(string id) =>
            await TryFindAsync(id, Wait) ?? throw new ScreenException($"não achei \"{id}\" na tela do UniLab");

        public async Task<AutomationElement?> TryFindAsync(string id, TimeSpan limit)
        {
            var clock = Stopwatch.StartNew();
            while (true)
            {
                if (Find(id) is { } element)
                    return element;
                if (clock.Elapsed > limit)
                    return null;
                await Task.Delay(150, cancellationToken);
            }
        }

        public async Task UntilAsync(Func<bool> done, string otherwise)
        {
            var clock = Stopwatch.StartNew();
            while (!done())
            {
                if (clock.Elapsed > Wait)
                    throw new ScreenException(otherwise);
                await Task.Delay(150, cancellationToken);
            }
        }

        /// <summary>2.0.0: lista de seções com nome. 0.1.58: aba TSPrint e, dentro dela, outra aba.</summary>
        public async Task OpenSectionAsync(string name, string plainName, string oldId, string proof)
        {
            if (Find("settings-tab-tsprint") is { } old)
            {
                Click(old);
                Click(await FindAsync(oldId));
            }
            else
            {
                // O botão "Impressão" da barra lateral tem nome interno; o da seção, não.
                var section = Buttons(root).FirstOrDefault(b => b.Current.AutomationId.Length == 0 && b.Current.Name.Trim() is var text && (text == name || text == plainName));
                Click(section ?? throw new ScreenException($"não achei a seção {name}"));
            }
            await FindAsync(proof);
        }

        /// <summary>Os das pastas; a lista de baixo (texto) tem botões iguais.</summary>
        public IReadOnlyList<AutomationElement> EditButtons() =>
            [.. Buttons(Find("pdf-rules-body") ?? root).Where(b => b.Current.Name is var n && (n == "✎" || n.StartsWith("Editar regra", StringComparison.Ordinal)))];

        public async Task ChooseAsync(string id, string option)
        {
            var box = await FindAsync(id);
            static string Plain(string text) => text.Trim().Replace("Não", "Nao", StringComparison.OrdinalIgnoreCase);
            if (Plain(TextOf(box)) == Plain(option))
                return;
            var expand = (ExpandCollapsePattern)box.GetCurrentPattern(ExpandCollapsePattern.Pattern);
            expand.Expand();
            AutomationElement? item = null;
            await UntilAsync(() => (item = Items(box).Concat(Items(root)).FirstOrDefault(i => Plain(i.Current.Name) == Plain(option))) is not null,
                $"o UniLab não lista \"{option}\"");
            ((SelectionItemPattern)item!.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
            if (expand.Current.ExpandCollapseState == ExpandCollapseState.Expanded)
                expand.Collapse();
            await UntilAsync(() => Plain(TextOf(box)) == Plain(option), $"o UniLab não aceitou \"{option}\"");
        }

        private static IEnumerable<AutomationElement> Items(AutomationElement from) =>
            from.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem)).Cast<AutomationElement>();

        private static IEnumerable<AutomationElement> Buttons(AutomationElement from) =>
            from.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>();
    }
}
