using System.Diagnostics; using System.Windows.Automation; using WPSupportTools.App.Support; using WPSupportTools.Core.Modules.Unilab; using WPSupportTools.Core.Platform;
Console.OutputEncoding = System.Text.Encoding.UTF8; const string cfg = UnilabCloud.ConfigPath, log = UnilabTSPrintLog.Path;
void Arvore() { var p = Process.GetProcessesByName("Unilab").First(x => x.MainWindowHandle != 0); foreach (AutomationElement e in AutomationElement.FromHandle(p.MainWindowHandle).FindAll(TreeScope.Descendants, Condition.TrueCondition)) { var c = e.Current; if (c.AutomationId.Length > 0 || c.Name.Length > 0) Console.WriteLine($"   {c.ControlType.ProgrammaticName[12..]} id='{c.AutomationId}' nome='{(c.Name.Length > 60 ? c.Name[..60] : c.Name)}'"); } }
string Regras() => System.Text.RegularExpressions.Regex.Replace(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(cfg))!["tsprint"]!["pdfRules"]!.ToJsonString(), "\"rotate180.*?none\"", "");
string Log(int n) { using var f = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); return string.Join("\n", new StreamReader(f).ReadToEnd().Split('\n').Where(l => l.Contains("[nav]") || l.Contains("[tsprint]")).TakeLast(n).Select(l => "   " + l)); }
async Task Passo(string nome, Func<Task<string?>> f) { var t = Stopwatch.StartNew(); string? r; try { r = await f(); } catch (Exception e) { r = e.ToString(); } Console.WriteLine($"## {nome}: {r ?? "DEU CERTO"} em {t.ElapsedMilliseconds} ms; processos {Process.GetProcessesByName("Unilab").Length}, principal {Process.GetProcessesByName("Unilab").FirstOrDefault(x => x.MainWindowHandle != 0)?.Id}"); if (r is not null) Arvore(); }
await Task.Run(async () => {
  var u = new UnilabWindow(); var ct = CancellationToken.None; Console.WriteLine("## antes " + Regras());
  await Passo("reiniciar impressao", () => u.RestartPrintingAsync(ct)); Console.WriteLine(Log(4));
  await Passo("trocar a da pasta root", () => u.ApplyAsync(null, [new("root", "Impressora B", true)], ct)); Console.WriteLine("## " + Regras());
  await Passo("pasta nova e conexao", () => u.ApplyAsync(new("http://imp.unilab.app.br:3080/tsprint", "00000", "00000ensaio02", "00000aaa"), [new("etiq", "Impressora A", true), new("root", "Impressora A", true)], ct)); Console.WriteLine("## " + Regras());
  var j = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(cfg))!; Console.WriteLine($"## usuario {j["tsprint"]!["rdpUser"]} senha certa {(string?)j["tsprint"]!["password"] == "00000aaa"} licenca {j["user"]}");
  await Passo("impressora que nao existe", () => u.ApplyAsync(null, [new("root", "Nao Existe", true)], ct)); Console.WriteLine("## " + Regras());
  await Passo("reiniciar de novo", () => u.RestartPrintingAsync(ct)); Console.WriteLine(Log(6));
});
