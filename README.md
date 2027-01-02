# WP Support Tools

Ferramenta Windows de primeiro atendimento para as unidades do Grupo WP.
O funcionário abre o aplicativo, clica em **Corrigir problema de impressão**, e o aplicativo
executa uma sequência fixa de procedimentos de manutenção, mostrando o progresso passo a passo.

> **Status atual (v0.9.15):** impressão da WP (fila + spooler + TSPrint) e botão **"Instalar o UniLab"**
> (UniLab novo da Uniware, com licença e TSPrint embutido). Nos PCs com o UniLab novo, os botões de impressora
> conferem o TSPrint dele; se o PC também tiver o TSPrint antigo (unidades que usam as duas versões), arrumam os dois.

---

## Tecnologia

| Item | Escolha |
|---|---|
| Linguagem / plataforma | C# com **.NET 10 (LTS)** |
| Interface | **WPF** (nativa do Windows) |
| Ações no Windows | APIs do .NET/Windows (ex.: `ServiceController`, `System.IO`) e, quando necessário, PowerShell com script fixo embutido |
| Elevação | UAC (mecanismo oficial do Windows), sob demanda |
| Distribuição | Um único `WPSupportTools.exe`, sem dependências |

## Estrutura

```
WPSupportTools.sln
├── src/
│   ├── WPSupportTools.Core/            Lógica (sem interface)
│   │   ├── Procedures/                 Contrato de procedimento, sequência
│   │   ├── Execution/                  Executor determinístico, eventos, protocolo do modo elevado
│   │   ├── Logging/                    Log local em arquivo
│   │   └── Modules/
│   │       ├── ModuleCatalog.cs        Módulos exibidos na tela inicial
│   │       ├── SequenceCatalog.cs      Lista FECHADA de sequências executáveis
│   │       └── Printing/               Impressão
│   │           ├── Correction/
│   │           │   ├── PrintingFixSequence.cs    ← ordem das etapas
│   │           │   └── Procedures/               ← um arquivo por procedimento
│   │           └── Diagnostics/                  (futuro)
│   └── WPSupportTools.App/             Interface WPF + modo elevado
│       ├── Elevation/                  UAC, canal local com o processo administrador
│       ├── ViewModels/
│       └── MainWindow.xaml
└── tests/WPSupportTools.Core.Tests/    Testes automatizados
```

Módulos futuros (UniLab, Rede, Telefonia) entram como novas pastas em `Modules/`, registradas em
`ModuleCatalog` e `SequenceCatalog`. Nada mais precisa mudar.

## Sequência de impressão (atual)

Procedimento manual da WP, definido em
`src/WPSupportTools.Core/Modules/Printing/Correction/PrintingFixSequence.cs`:

```
1. Ver se a fila de impressão está travada (documento com erro).
   Se SIM → cancelar os documentos da impressora travada, net stop / net start spooler; se for compartilhada
            por outro computador e a fila não limpou, excluir e conectar de novo; conferir se destravou.
   Sempre → a impressora A4 responde (cabo USB, rede ou o computador que compartilha)? Se responde, mas o Windows
            a marcou como offline, voltar para online.
   Sempre → a impressora A4 do TSPrint (pasta "root") existe e está funcionando? Se não, e houver
            outra funcionando, trocar no TSPrint (havendo várias, pela padrão do Windows).
   Sempre → ver se o TSPrint está aberto; se não estiver, abrir. No fim, conferir se ele ficou aberto.
```

| # | Etapa | ID (log) | Quando roda | Admin |
|---|---|---|---|---|
| 1 | Verificando fila de impressão | `printing.check-queue` | sempre | não |
| 2 | Cancelando documentos travados | `printing.cancel-stuck-jobs` | fila travada | sim |
| 3 | Parando serviço de impressão | `printing.stop-spooler` | fila travada | sim |
| 4 | Limpando arquivos da fila | `printing.clear-spool-files` | fila travada | sim |
| 5 | Iniciando serviço de impressão | `printing.start-spooler` | fila travada (**sempre**, se o spooler foi parado) | sim |
| 6 | Cancelando documentos restantes | `printing.cancel-remaining-jobs` | fila travada | sim |
| 7 | Reconectando impressora compartilhada | `printing.reconnect-shared` | fila travada, ainda com documento e impressora compartilhada por outro computador | não |
| 8 | Conferindo se a fila destravou | `printing.recheck-queue` | fila travada | não |
| 9 | Testando a comunicação com a impressora | `printing.communication` | sempre | não |
| 10 | Liberando a impressora no Windows | `printing.bring-online` | fila em pausa, ou responde mas o Windows a marca como offline | sim |
| 11 | Conferindo a conexão do TSPrint | `printing.tsprint-server` | sempre | não |
| 12 | Conferindo a impressora A4 no TSPrint | `printing.tsprint-printer` | sempre | não |
| 13 | Verificando o TSPrint | `printing.check-tsprint` | sempre | não |
| 14 | Abrindo o TSPrint | `printing.start-tsprint` | TSPrint fechado | não |
| 15 | Conferindo se o TSPrint ficou aberto | `printing.tsprint-open` | sempre | não |

**Conexão do TSPrint (padrão WP, igual em todas as unidades):** servidor **Compartilhado**, 20 processos,
intervalo 2 s, URL `http://imp.unilab.app.br/tsprint`, código ADM `01451`, porta 3080 (`TSPrintServerSettings`).
- **Usuário RDP:** mantém o que já está no TSPrint; se estiver vazio ou no padrão de fábrica (`00000Cent00`),
  usa a linha `Usuario=` (sem o "@") do `.ini`/`.txt` da pasta do disco C: com "unilab" no nome
  (ex.: `C:\Rede_Unilab\Unilab.ini`, seção `[CLOUD]`).
- **Senha:** o TSPrint guarda criptografada (campo `token`). Se o TSPrint estiver sem senha, o app usa a que
  vem do build no GitHub (segredo `WPST_TSPRINT_TOKEN`); compilações locais saem sem ela. Nunca vai para o log.
- Se tudo já está no padrão, nada muda. Se algo muda, o TSPrint é fechado, o arquivo geral é gravado
  (cópia do anterior em `%LOCALAPPDATA%\WPSupportTools\Backups`) e o TSPrint é reaberto.
- Depois de reconfigurar, o TSPrint pode ficar sem impressoras: as etapas seguintes criam as pastas `root`
  (A4), `pdf` (Microsoft Print to PDF, só baixa) e `etiq` (Zebra), seguindo os campos das pastas existentes.

**Comunicação com a impressora (v0.9.2, `PrinterLink`):** só testa, não imprime nada.
- **USB:** a porta tem aparelho ligado? Se não: "desligada ou com o cabo solto".
- **Rede:** tenta as portas 9100, 515 e 631 e o ping, duas vezes (a primeira pode só acordar a impressora). Se este PC
  está sem rede, diz isso em vez de culpar a impressora. Responde ao ping mas não imprime: só conta como problema se o
  Windows também a marca como offline.
- **Compartilhada:** o computador que compartilha responde (portas 445 e 139 ou ping)?
- **Porta WSD** (impressora que o Windows achou sozinho, WSD ou IPP): o endereço vem das propriedades do dispositivo
  (`DiscoveredPrinterAddress`). Ele pode mudar sem atrapalhar a impressão, então a falta de resposta só conta se o
  Windows também a marca como offline.
- A etapa só falha se nenhuma impressora A4 serve. Aí a tela mostra o motivo e o que fazer, com "Testar de novo". Se outra responde, a etapa 12 decide a troca, tratando a que não
  respondeu como desligada. **Endereço que mudou só é avisado:** trocar sozinho poderia mandar um laudo para outro lugar.
- **Offline por engano** (`WindowsPrinterOnline`): desmarca "Usar impressora offline". Em impressora de rede, se não era
  isso ou se o offline voltou, desliga o "Status SNMP" da porta; nessa impressora o Windows deixa de avisar "sem papel".

**TSPrint aberto (v0.9.8, `TSPrintSituation`):** nenhum botão de impressora termina certo com o TSPrint fechado. Até a
v0.9.7, com a fila travada, o app pulava essa parte (caso de Petrópolis), e "Sai desconfigurada" nem olhava.
- **Só o TSPrint antigo:** o app abre.
- **Só o UniLab novo:** o TSPrint é o de dentro dele. O app não abre o UniLab (caso da Coral: abria uma segunda janela);
  diz "O UniLab está fechado", o que fazer e "Testar de novo".
- **Os dois:** UniLab novo sem licença, ou unidade trabalhando no UniLab antigo → abre o TSPrint antigo. Exceção: o novo
  também está aberto com o mesmo usuário RDP, porque os dois imprimiriam em dobro.
- **PC sem TSPrint:** não desfaz o conserto da fila.
- **Impressão desligada dentro do UniLab (v0.9.15, `UnilabTSPrintLog`):** se o servidor recusa a conexão, o UniLab desliga a
  impressão e continua aberto. O app lê o `main.log` dele (só os avisos de estado; nomes de documentos não são guardados):
  desligada ou sem conexão → falha, com o que fazer; documento que falhou há poucos minutos → só avisa.
- **Pasta com "Baixar" ou "Imprimir" em "Não" (v0.9.15):** com a impressora certa, o TSPrint ignora os documentos sem erro
  nenhum. Os botões ligam os dois, no TSPrint que a unidade usa.
- **Não fecha o UniLab à toa (v0.9.15):** "Iniciar maximizado" só é marcado ao instalar.

**Impressora A4 no TSPrint:** só impressoras físicas contam (PDF, XPS, OneNote, fax e Zebras ficam de fora).
- A do TSPrint está funcionando → nada muda.
- Está instalada mas precisa de atenção (sem papel, sem tinta/toner, tampa aberta, papel atolado) → avisa e
  não troca: trocar de impressora não resolve.
- Não está instalada ou está desligada/sem comunicação → troca para a outra que estiver funcionando.
  **Mais de uma → a padrão do Windows.** Nenhuma, ou várias e nenhuma é a padrão → avisa e pede o suporte, sem
  mexer no TSPrint.

Diagnóstico somente leitura para um PC com problema: `tools/diagnostico-impressoras.ps1`.

Etapas que não se aplicam aparecem como "não necessária". O aviso do UAC só aparece quando a fila
está travada (uma única vez para as etapas 2–6) ou na etapa 10. O processo de administrador recebe a lista das impressoras
travadas e mexe somente nelas. O TSPrint é aberto como o próprio usuário, nunca como administrador.

**Fila travada** = há ao menos um documento com status de erro, offline, sem papel, bloqueado ou pedindo
intervenção. Desde a v0.9.15 também conta o que está parado **sem erro nenhum** (`PrintQueueAnalyzer.Waiting`): "Excluindo"
há mais de 1 min; e, com a impressora A4 pronta, o primeiro da fila esperando há 5 min, ou "Imprimindo" há 10 min sem sair
página. Documento recente, saindo ou atrás de outro não conta. Em impressora de rede o documento preso fica "Imprimindo,
Retido": "Retido" sozinho não quer dizer impresso (a vigia e a etiqueta de teste liam assim). Spooler parado ou fila que não responde
(consulta demora mais de 10 s) também contam como travada.

### Regras de segurança por etapa

- **Cancelar documentos:** igual a "Cancelar todos os documentos" na janela da fila, feito pelo próprio
  serviço de impressão, **somente nas impressoras com documento travado**. Se a fila estiver tão travada que
  não deixa cancelar, a etapa não interrompe: segue para parar o serviço e limpar os arquivos.
- **Limpar arquivos da fila** (com o spooler parado): apaga os .SHD/.SPL **só das impressoras travadas**
  (identificadas pelo nome da impressora dentro do .SHD ou, quando o .SHD não deixa ver — ex.: documento vindo do
  TSPrint —, pelo número de um documento que acabou de ser cancelado nelas); se a fila nem pôde ser lida, apaga todos, como o
  técnico faz à mão. Só a pasta padrão `%SystemRoot%\System32\spool\PRINTERS`, sem subpastas nem links.
- **Parar spooler:** só o serviço `Spooler`. Se outro serviço depender dele e estiver rodando, não para nada.
- **Iniciar spooler:** roda **mesmo se uma etapa anterior falhar** — o spooler nunca fica desligado ao final.
  Se o serviço estiver desativado no Windows, não altera; informa o suporte.
- **Cancelar restantes:** documentos presos em "excluindo" podem voltar quando o spooler reinicia; são cancelados de novo.
  Se mesmo assim sobrar documento, faz como o técnico (que reinicia de novo pelo services.msc): para o serviço, limpa os
  arquivos desses documentos, religa e cancela mais uma vez — no mesmo pedido de administrador.
- **Reconectar compartilhada** (ex.: "ZDesigner TLP 2844 em 192.168.0.107"): só se a fila ainda não limpou e a
  impressora é uma conexão com outro computador. Como o técnico faz: exclui a conexão e conecta de novo no mesmo
  computador e compartilhamento. Antes de excluir confere que esse computador responde e ainda compartilha a
  impressora; se não, não mexe em nada. Só a conexão do usuário (sem administrador); se era a padrão, volta a ser;
  Zebra volta para o tamanho e as opções padrão.
- **Conferir fila:** a fila das impressoras tratadas tem que ficar **vazia**; se sobrar qualquer documento,
  a correção falha e orienta chamar o técnico (spooler ligado).
- **TSPrint:** só verifica o processo `TSPrint` da sessão do usuário; só abre o executável do caminho fixo
  `C:\Rede_Unilab\TSPrint\TSPrint.exe` (`PrintingConstants.TSPrintExecutablePath`). Da configuração do TSPrint,
  usa o arquivo de impressoras (`conf\print_doc_cnf.data`) e o arquivo geral (`conf\geral_cnf.data`, conexão
  com o servidor). Só altera o que está fora do padrão WP (ver acima); o TSPrint é fechado antes e reaberto
  depois, e uma cópia do arquivo anterior fica em `%LOCALAPPDATA%\WPSupportTools\Backups`. A senha do servidor
  nunca é registrada no log. O TSPrint antigo é aberto com o parâmetro `A`, como no atalho "Servidor de
  Impressão": sem ele abre "Parado" e não imprime (v0.8.1).

### Regras de execução

- As etapas rodam **na ordem**, uma de cada vez.
- **Na primeira falha a sequência para.** As etapas seguintes são marcadas como "não executadas",
  exceto religar o spooler, que sempre roda se ele tiver sido parado.
- Não há novas tentativas nem ações alternativas automáticas.
- Cada etapa tem tempo limite; estourar o tempo conta como falha — inclusive quando o Windows trava numa
  chamada (ex.: spooler sem resposta): a etapa é abandonada e a janela volta a responder.
- A janela não pode ser fechada no meio da manutenção (para não deixar o spooler parado).

## UniLab novo (botão "Instalar o UniLab")

A atendente informa a **licença** (ex.: `@01451exemplo01`, o usuário do UniLab da estação). Depois:

| # | Etapa | ID (log) | Admin |
|---|---|---|---|
| 1 | Conferindo a licença | `unilab.license` | não |
| 2 | Procurando a versão mais nova do UniLab | `unilab.check` | não |
| 3 | Baixando, conferindo e instalando o UniLab (só se não estiver na mais nova) | `unilab.install` | **sim** |
| 4 | Preenchendo a licença e configurando o TSPrint | `unilab.configure` | não |
| 5 | Desligando o TSPrint antigo | `unilab.legacy-tsprint` | não |
| 6 | Abrindo o UniLab | `unilab.open` | não |

- **Download:** a versão mais nova entre os dois endereços da Uniware (x64 nos Windows de 64 bits):
  `https://updates.uniware.com.br/unilab-cloud/latest.yml`, de onde o próprio UniLab se atualiza (v0.9.13), e a página
  `https://uniware.com.br/updates/cloud/novo/`. A 2.0.0 saiu só no primeiro. O instalador **não tem assinatura digital**;
  só é aceito se tiver o tamanho e o código de conferência (SHA-512) anunciados e os dados internos UNIWARE / Unilab na versão do nome do arquivo. Baixar, conferir e instalar acontecem dentro do
  processo de administrador, numa pasta protegida em ProgramData; o lado do usuário só informa o nome oficial do
  arquivo e a versão. Instalação silenciosa (`/S`), para todos os usuários, em `C:\Rede_Unilab\Unilab`.
- **Licença e TSPrint embutido** (`C:\rede_unilab\dados\Unilab\data\config.json`): `user` = licença e
  "Iniciar maximizado" marcado; TSPrint ligado com servidor `http://imp.unilab.app.br:3080/tsprint`, código ADM
  (5 primeiros dígitos), usuário RDP (licença sem @) e senha. A senha é **sempre código ADM + "aaa"** (ex.:
  `01451aaa`), gravada mesmo que já exista outra: a do TSPrint antigo (e a do segredo `WPST_TSPRINT_TOKEN`) o
  servidor recusa (401 "Autenticação de cliente inválida"). A tela do UniLab sempre mostra o campo Senha vazio,
  mesmo com senha gravada.
  Pastas: `root` (A4: a do TSPrint antigo, se funcionando, senão a que estiver funcionando; havendo várias, a padrão do Windows), `pdf` (Print to PDF, só
  baixa) e `etiq` (Zebra; baixar e imprimir, sem girar, tamanho real). As pastas `root` e `etiq` são sempre
  criadas; sem impressora encontrada, ficam sem impressora e com baixar/imprimir em "Não" (com "Sim" e sem
  impressora o UniLab imprimiria na impressora padrão do Windows), e as impressões esperam no servidor. Quando a
  impressora aparece, os botões de impressora a conectam e ligam baixar/imprimir. Com a Zebra encontrada, as
  preferências dela vão para o padrão (50,8 × 25,4 mm e gráficos). O UniLab é fechado antes de gravar e,
  ao abrir, liga o TSPrint sozinho (botão da impressora verde).
- **TSPrint antigo:** os dois puxariam as mesmas impressões, então o antigo é fechado, sai da inicialização do
  Windows e o atalho do UniLab antigo sai da área de trabalho (atalhos guardados em
  `%LOCALAPPDATA%\WPSupportTools\Backups`).
- **Depois:** nos PCs com `C:\Rede_Unilab\Unilab\Unilab.exe`, as etapas de TSPrint dos botões de impressora
  usam o config.json do UniLab (pastas root/etiq) e nunca abrem o UniLab (se ele estiver fechado, só avisam). Com o UniLab aberto e a configuração precisando mudar, ele é fechado para gravar e reaberto.
- **Pasta do TSPrint antigo:** `C:\<pasta do UniLab>\TSPrint`, e a pasta do UniLab varia por unidade
  (Rede_Unilab, Unilab, Unilab Web, Unilab Sonda...). O app procura nas pastas do C: com "unilab" no nome uma
  subpasta `TSPrint` com o `TSPrint.exe` ou a `conf`; havendo mais de uma, usa a que está aberta agora, senão a de
  configuração gravada mais recentemente, senão a Rede_Unilab (v0.7.6). O log mostra a pasta usada.
  Fora das pastas do UniLab ele também procura em `C:\TSPrint`, `C:\<qualquer pasta>\TSPrint`, Arquivos de Programas
  e na pasta do TSPrint aberto, mas só aceita a que tiver a configuração (`conf\print_doc_cnf.data` ou
  `geral_cnf.data`), para não confundir com o TSPrint do UniLab novo (v0.7.7). Sem achar, o log diz onde procurou.
- **PC com os dois TSPrint** (o do UniLab novo e o antigo, que tem o arquivo de configuração próprio): as etapas
  "Conferindo a conexão do TSPrint", "Conferindo a impressora A4 no TSPrint" e "Conferindo a etiquetadora no
  TSPrint" arrumam os dois (v0.7.5). A mensagem diz o resultado de cada um ("UniLab novo: … TSPrint antigo: …") e
  a etapa falha se qualquer um falhar. O antigo só é reaberto se já estava aberto; o app nunca abre um que estava fechado.
  UniLab novo instalado mas **sem licença** num PC com o TSPrint antigo: a unidade ainda usa o antigo, então o novo
  é deixado de lado em vez de derrubar a correção (v0.8.1). Sem o TSPrint antigo, continua pedindo "Instalar o UniLab".

**Lista de impressoras:** pelo WMI (`Win32_Printer`); se ele der erro (acontece em alguns PCs com a fila
funcionando), a lista vem direto do serviço de impressão (`EnumPrinters`, nível 2) e o log registra o erro do WMI
(v0.7.7). Só se as duas falharem o app diz que o serviço de impressão travou e pede para reiniciar o computador.

## Etiquetadora (botão "Problema na etiquetadora")

A funcionária escolhe **"Não sai nada"** ou **"Sai desconfigurada"** (desde a v0.9.15, este também limpa a fila travada). Padrão WP em `docs/padrao-etiquetadoras.md`.

**Escolha da etiquetadora:** só drivers `ZDesigner`. **Vale sempre a do TSPrint** (pasta `etiq`: no `config.json`
do UniLab novo ou, sem ele, no `print_doc_cnf.data` do TSPrint antigo), não importa quantas Zebras estejam
ligadas, desde que esteja instalada, ligada e, se for USB, com o aparelho conectado (v0.7.5). Se ela estiver
desligada ou numa porta USB sem aparelho (Zebra trocada), ignora cópias offline e, se houver mais de uma ligada,
usa a **conectada por USB agora** (trocar a Zebra deixa a antiga instalada e o Windows cria "(Copiar 1)"; o app
vê no registro quais portas USB001... têm aparelho, em `DeviceClasses\{28d78fad-...}\#\Control\Linked`). Sem
isso, deixa de fora as de porta USB sem aparelho e usa a única que sobrar, **a última que funcionou neste PC**
(anotada quando a funcionária responde "Funcionou", em `%LOCALAPPDATA%\WPSupportTools\etiquetadora.json`),
qualquer uma se todas estiverem **no mesmo endereço de rede** (a mesma Zebra instalada várias vezes; endereço lido
das portas em `Control\Print\Monitors\*\Ports`) ou a padrão do Windows (v0.7.6). **Se nada disso decide** (v0.8.1): manda para cada uma um comando que não
imprime (ZPL `~HS`, EPL `N`) e espera até 8 s. A que entregou (fila vazia) é a conectada: só ela é usada e vai para o
TSPrint. Se mais de uma entregou, ou nenhuma (aparelho desligado, fila parada), **ajusta todas**: tamanho e gráficos,
calibração e etiqueta de teste em cada uma; o TSPrint fica com a dele, a padrão do Windows ou a primeira.
Na disputa entre várias, as instaladas numa porta paralela/serial (LPT1, COM3...) também ficam de fora, porque nos PCs
das unidades não há Zebra nelas; uma assim só é usada se for a única ligada ou a do TSPrint (v0.7.8). Conexões com
Zebra compartilhada por outro PC não usam os dados das portas deste PC (a "USB001" delas é a do outro computador).
A escolhida passa a ser a da pasta `etiq` (TSPrint antigo ou UniLab novo). O "Instalar o UniLab" usa a
mesma escolha. Se todas estiverem offline, avisa
"desligada ou desconectada" e não faz mais nada.

| "Não sai nada" | "Sai desconfigurada" |
|---|---|
| 1. Localizando a etiquetadora | 1. Localizando a etiquetadora |
| 2–3. Se o Windows não listou as impressoras: reiniciar o serviço de impressão e localizar de novo | 2–3. Idem |
| 4. Fila **só da etiquetadora**: qualquer documento parado conta | 4. Conferindo tamanho (50,8 × 25,4 mm, retrato) e gráficos |
| 5–11. Se houver: cancelar, parar spooler, limpar arquivos da Zebra, iniciar, cancelar restantes, reconectar compartilhada, conferir vazia | 5. Se fora do padrão: corrigir nas preferências do usuário |
| 12. Conexão do TSPrint | 6–7. Tirar da pausa ou do offline por engano; calibrar (ZPL `~JC` / EPL `xa`) |
| 13. TSPrint imprimindo etiquetas nessa Zebra? Se não, troca | 8. Conexão do TSPrint |
| 14–15. TSPrint aberto? Se não, abre | 9. TSPrint imprimindo etiquetas nessa Zebra? Se não, troca |
| 16. Tirar da pausa ou do offline por engano | |
| 17. Etiqueta de teste | 11–12. TSPrint aberto? Se não, abre |
| 18. TSPrint ficou aberto? | 13–14. Etiqueta de teste; TSPrint ficou aberto? |

**Serviço de impressão travado (v0.7.8):** se o Windows não responde ao listar as impressoras, a etapa 1 não falha:
as etapas 2–3 reiniciam o serviço de impressão (parar e iniciar, sem apagar documentos) e procuram a etiquetadora
de novo. Só se continuar travado o app pede para reiniciar o computador. Com a lista normal, 2–3 ficam "Não necessário".

**Etiqueta de teste conferida (v0.9.7):** o app espera até 20 s a etiqueta sair da fila do Windows. Se não sair, falha com
o motivo que o Windows der ("sem etiqueta", "com a tampa aberta") ou "A etiqueta de teste não saiu", o que conferir e
"Testar de novo". Sair da fila quer dizer que a Zebra recebeu, não que imprimiu; por isso a tela ainda pergunta.
**Fila em pausa:** os dois botões de impressora tiram a pausa, cada um só das suas impressoras (compartilhadas ficam de
fora). A vigia do serviço não tira, porque alguém pode ter pausado de propósito. **Driver que o app não conhece**:
só o tamanho é ajustado, e isso aparece na tela final e na mensagem do suporte.

A etiqueta de teste é enviada direto à impressora (RAW), porque a página de teste do Windows sai em branco
no padrão WP. Se a etiqueta de teste sai e a do UniLab não, o problema está no TSPrint/UniLab.

**Configuração modelo (técnico):** com uma Zebra deixada exatamente no padrão, rode
`WPSupportTools.exe --capturar-modelo`. Não altera nada: grava em `Área de Trabalho\WPST-configuracao-modelo`
um `.wpst-modelo.json` por Zebra (preferências completas do driver, incluindo o bloco interno com escuridão,
modo, offsets e gráficos, mais driver e versão) e uma cópia de reserva do Windows (`printui /Ss`).
Passo a passo em `docs/padrao-etiquetadoras.md`.

**ZDesigner ZPL** (ZD220 e ZD230, que são o mesmo driver; versão nova e, desde a v0.9.10, a 8.6.4): em "Opções de impressão", Escuridão **26** e Modo de impressão **Térmico direto**
(o driver vem com 15 e Transferência térmica). Em "Opções de gráficos", Interpolação em **Clipart**, Modo de
transferência em **Impressão direta** e Tipo de gráfico **ZIP** (o driver vem em Foto). Tudo fica no bloco interno
das preferências; as posições foram mapeadas no ZD220 ZPL e só são alteradas quando o bloco tem exatamente esse
formato (assinatura "NICELbl", 13482 bytes); outro driver fica como está. Conferido no driver real: a tela mostra
26 e Térmico direto. Também é aplicado pelo "Instalar o UniLab" quando ele encontra a Zebra.

**TLP 2844** (driver EPL "ZDesigner TLP 2844"): Darkness **13**, Dithering **None** e **rotate 180°** marcado,
além do tamanho. Darkness e Dithering ficam numa área do bloco interno protegida por um CRC-16; o app recalcula o
CRC (sem ele o driver descarta as opções). Conferido no driver real: a tela de preferências mostra os valores
gravados pelo app. Só é alterado com o bloco exatamente nesse formato (1533 bytes, modelo "ZDesigner TLP 2844").

**Ainda não feito:** conferir/corrigir velocidade e offsets da ZPL (depende da "configuração
modelo" — ver docs). GC420t: opções não mapeadas (o driver travou ao abrir as preferências no PC de teste).
Comandos de calibração a validar com cada modelo.

## Teste da internet (fim do "Computador lento ou travando")

Até a v0.9.1 havia também um botão "Testar a internet"; saiu na v0.9.2, porque na unidade o "Computador lento" já faz o
teste e o suporte usa o Speedtest. Só mede: não altera nada e não pede administrador. Etapas (`Modules/Network`):

| Etapa | O que conclui |
|---|---|
| 1. Cabo ou Wi-Fi | sem rede / roteador não deu endereço |
| 2. Roteador | guarda se respondeu (não responder sozinho não é falha) |
| 3. Internet | sem internet: roteador não responde, operadora, nomes (DNS) ou rede bloqueando |
| 4. UniLab | o servidor de impressão (`imp.unilab.app.br:3080`) responde? |
| 5. Velocidade e quedas | lenta (< 5 Mbps de download ou < 1 de envio), caindo (≥ 10% de perda, dizendo se é do cabo ou da operadora) ou demorada (≥ 250 ms) |

A velocidade é medida no teste público da Cloudflare (`speed.cloudflare.com`), por até 10 s e 130 MB, com bytes sem
conteúdo. Se ele estiver bloqueado, o teste diz que não conseguiu medir, sem acusar problema.

## Computador lento (botão "Computador lento ou travando", v0.7.9)

Procura a causa, limpa temporários e termina com o teste da internet (`Modules/Computer`). **Não** remove programas,
não fecha nada e só reinicia se a funcionária clicar em "Reiniciar o computador" e confirmar.

| Etapa | O que conclui |
|---|---|
| 1. Tempo ligado | ≥ 7 dias ou atualização esperando → sugere reiniciar |
| 2. Memória | PC de 4 GB, ou ≥ 90% em uso |
| 3. Programas pesados | quem usa ≥ 30% do processador ou ≥ 35% da memória (só mostra o nome) |
| 4. Temporários do usuário | apaga de `%LOCALAPPDATA%\Temp` e `CrashDumps` o que tem mais de 7 dias |
| 5. Sobras do Windows | só com o serviço instalado (sem ele pediria senha): arquivos soltos de `Windows\Temp` (7 dias) e `SoftwareDistribution\Download` (30 dias, se não houver atualização esperando) |
| 6. Disco | com defeito, cheio (< 3 GB), quase cheio (< 10 GB) ou HD mecânico |
| 7–11. Internet | as mesmas do teste acima |

**Limpeza:** a lista de pastas é fechada (`WindowsCleanupFolders`); Downloads, Documentos e Lixeira nunca entram. Não
segue atalhos de pasta, não mexe no que está em uso nem nas pastas do UniLab/TSPrint. Em `Windows\Temp`, onde qualquer
usuário grava, o serviço só apaga arquivos soltos: entrar em subpastas com a conta do sistema permitiria trocar uma
pasta por um atalho e fazê-lo apagar outra coisa.

**Resposta:** o diagnóstico termina numa resposta (`Verdict`), verde, amarela ou vermelha, em vez de "Correção
concluída". Vermelha conta como falha no painel (com o log); amarela e verde perguntam se melhorou.

## Área do técnico (em "Mais opções", v0.8.1)

Pede a **senha da Área do técnico** (v0.9.0), depois da permissão de administrador do Windows. No `.exe`, que é
público, vai só o resumo dela (PBKDF2-SHA256, 600 mil voltas), calculado pela compilação a partir do segredo
`WPST_SENHA_TECNICO`. Cinco erros travam a janela. Versão sem o segredo: a área não abre. Como configurar:
`docs/instalacao-e-atualizacao.md`, seção 1c.

Abre outra janela, **sempre com a senha de administrador** (`--tecnico`, via UAC). Nunca passa pelo serviço: ele
executa sem senha para qualquer usuário do PC, então ferramenta de técnico não pode estar na lista dele.

**Mapa do disco** (`Modules/Technician`): mostra em blocos o que ocupa espaço, pasta por pasta, e os 200 maiores
arquivos. Só lê nomes e tamanhos; não há botão de apagar. Não segue atalhos de pasta, mas entra no OneDrive
(arquivos que estão só na nuvem contam zero). Arquivos repetidos por "hard link" contam mais de uma vez, então a
pasta `Windows` aparece um pouco maior do que é.

**Remover apps** (v0.8.1, `AppCatalog`, `AppCleanup`, `WindowsAppInventory`): lista os apps da Store (de todos os
usuários e os provisionados, que voltariam a cada usuário novo) e os programas instalados para o computador, em três
grupos:
- **Lixo conhecido, já marcado:** Xbox, Clima/Notícias (MSN), Solitaire, Dicas, Skype, Spotify, Candy Crush, Cortana,
  Vincular ao Celular, propaganda do Microsoft 365 e afins; e os antivírus de brinde (McAfee, Norton, Avast, AVG,
  Avira, WildTangent).
- **Outros, desmarcados:** o técnico decide (TeamViewer, OneDrive, antivírus que pode ser o pago da empresa...).
- **Protegidos, fora da lista** (só contados): base do Windows (Store, App Installer/winget, Fotos, Calculadora,
  Ferramenta de Captura, extensões de mídia, Visual C++, .NET, Edge), drivers e utilitários de fabricante (Intel,
  Realtek, NVIDIA, AMD, HP, Dell, Lenovo...), impressão (Zebra, Brother, Epson...), UniLab, TSPrint, leitor biométrico
  e o que a WP instala (AnyDesk, RustDesk, Chrome, Acrobat, WinRAR, Flameshot, Office, WP Support Tools). Mesmo se
  pedido, um protegido não é removido. O Windows Defender é parte do Windows e não aparece.

Pergunta antes de remover. Store: `Remove-AppxPackage -AllUsers` e `Remove-AppxProvisionedPackage`. Programas: MSI
sem janela (`msiexec /x {código} /qn`), o comando silencioso que o programa informa, ou a janela do próprio
desinstalador (o app espera o técnico terminar). Depois confere se saiu mesmo. Só lê programas de HKLM: os de HKCU são
do usuário que digitou a senha de administrador, e qualquer usuário pode gravar lá um comando que a janela elevada
executaria.

**Instalar programas** (v0.9.0, `ProgramSetup`, `WindowsProgramInstaller`): AnyDesk, RustDesk, Chrome, Acrobat Reader,
WinRAR, Flameshot, Convert Touch e Office; os que faltam no PC já vêm marcados. Lista fechada. Baixa do site do fabricante, para o computador
todo e sem janela, com o endereço e o SHA-256 do catálogo público da Microsoft (`winget-pkgs`, `OfficialInstaller`), sem
precisar do winget, que falta em muito Windows recém-instalado (v0.9.4). Chrome e AnyDesk publicam a versão nova no mesmo
endereço: se o SHA-256 ainda não bate, só vale com a assinatura digital do fabricante. Se o site falhar, tenta o
`winget.exe` da pasta protegida do Windows (nunca o atalho do perfil do usuário). O workflow "Testar instaladores"
instala todos de verdade num Windows do GitHub, menos o RustDesk. O RustDesk não está no catálogo: vem do GitHub oficial, com SHA-256 e assinatura digital conferidos, e recebe o servidor da WP (segredo
`WPST_RUSTDESK`). A senha fixa do RustDesk **não** vai no app: o técnico digita. Depois de cada um, confere se entrou.
Se o PC já tem o RustDesk com outro servidor (ou sem nenhum), a linha vem marcada como "falta o servidor da WP" e o mesmo
botão grava a configuração (`rustdesk --config`, v0.9.2), lendo de volta para conferir. O botão de copiar e colar só
aparece se o RustDesk não aceitar. "Parar" espera o programa atual terminar. O UniLab tem botão próprio.

Desde a v0.9.9:
- **Convert Touch** (`ConvertTouchInstaller`): o `.msi` de 64 bits mais novo da página da Convert, aceito só com a
  assinatura digital da CONVERT COMPANY LTDA, e instalado para o computador todo (o padrão dele é só para o usuário).
- **Office Professional Plus 2016 em português** (`OfficeSetup`): direto da Microsoft, pelo instalador dela. **Não vem
  marcado** e fica sem ativar: a licença é da WP. Não entra se o PC já tiver algum Office ou Microsoft 365. O app não
  mexe na versão nem nas atualizações do Office para esconder aviso de licença.

## Vigia da impressão (serviço, v0.9.0)

O serviço confere a impressão uma vez por minuto (`Modules/Printing/Watch/PrinterWatchdog.cs`) e destrava sozinho:

| O que vê | O que faz |
|---|---|
| Serviço de impressão parado em duas conferências seguidas | liga de novo (se não estiver desativado) |
| Documento com erro há 3 min, ou "imprimindo" sem sair página há 10 min, com a impressora pronta | reinicia o serviço de impressão **sem apagar a fila**; o Windows tenta o mesmo documento de novo |
| Impressora USB ou de rede que responde, mas está marcada como offline em duas conferências seguidas | volta para online |

Não age com a impressora desligada, sem papel, em pausa ou com o cabo solto, durante uma manutenção, nem enquanto outra
impressora estiver imprimindo. Cada documento causa no máximo um reinício por dia, e nunca há dois em menos de 15 min.
**Nunca apaga documento** (pode ser laudo). Tudo vai para o log do serviço, com "Vigia:".

Ao iniciar, o serviço também deixa a comunicação mais estável (`WindowsPrinterStability`): com impressora USB, desliga a
economia de energia do USB; com impressora compartilhada, o PC não dorme sozinho na tomada.

A cada entrada no Windows (`--ajustes-impressoras`, registrado na chave Run do computador) e ao abrir o app, para o
usuário: **gráficos de todas as Zebras em None** (`ZebraGraphicsKeeper`, só os gráficos) e a impressora padrão deixa de
mudar sozinha ("Permitir que o Windows gerencie minha impressora padrão" desligado).

## Versão de cada PC no painel (serviço, v0.9.1)

Depois de cada procura por atualização o serviço avisa o painel (`ComputerSignal`, tabela `sinais`): versão, unidade e
como foi a procura. Vai ao ligar, quando algo muda e uma vez por dia; sem nome de computador nem de pessoa. O rodapé do
app instalado mostra o código do PC ("PC 3F9A1C"), o mesmo do painel, para achar o computador certo.

## Saúde do computador no painel (serviço, v0.9.5)

O serviço mede o PC a cada 10 min e manda ao painel 10 min depois de ligar e a cada 4 h (`ComputerCare`, tabela `saude`).
Só lê. Vão medidas, sem nome de computador nem de pessoa; **o que é alerta quem decide é o painel** (`src/health.js`),
para dar para mudar os limites sem atualizar os computadores.

| Medida | De onde vem |
|---|---|
| Defeito, desgaste e erros do disco do Windows | WMI (`MSFT_PhysicalDisk`, `MSFT_StorageReliabilityCounter`) e eventos 7 e 52 do disco em 30 dias |
| Espaço livre, HD ou SSD, memória, dias ligado, reinício pendente | os mesmos do "Computador lento" |
| Lentidão | parte das medidas com processador ≥ 85% ou memória ≥ 90%; precisa de 1 h de medidas |
| Apagou sozinho / tela azul | evento Kernel-Power 41 em 30 dias; com código de erro é tela azul, com o botão segurado não conta |
| Hora em que apagou e em que ligou de novo (v0.9.11) | evento 6008 do mesmo religamento, pelos dados binários (o texto muda com o idioma); até 20 por PC |

**Fonte:** o Windows não mede a fonte. Apagar sozinho várias vezes é só suspeita: pode ser ela, a tomada, falta de luz ou
alguém desligando no estabilizador. O painel separa pelos horários: religado logo em seguida, só no outro dia, ou junto com
outro PC da unidade. **Dias ligado** conta desde o último *reinício*: com a Inicialização rápida, desligar não zera.
Muitos SSDs não informam o desgaste. Precisa da migração `20261228000000_saude_dos_computadores.sql` do painel e, desde a
v0.9.11, da `20261229120000_horarios_dos_desligamentos.sql`; sem elas o serviço só tenta de novo mais tarde.

## Licença do UniLab no painel (serviço, v0.9.10)

O serviço manda ao painel a licença gravada no PC (`UnilabLicenseReporter`, tabela `licencas`): a do UniLab novo, do
`config.json`, e a do antigo, do `.ini`. A cada 10 minutos vê se o UniLab está aberto e guarda a última vez em
`unilab-uso.json`, na pasta do programa. Vai ao ligar, quando muda e a cada 4 horas. Só a licença (o usuário da estação),
nunca a senha; o log não mostra a licença.

O painel usa isso em dois lugares: "PC sem sinal", com a licença do PC que sumiu, e "Licenças do UniLab", com a parada há
mais tempo primeiro. Daqui não dá para diferenciar PC queimado de PC desligado: ele acusa depois de 2 dias calado se outro
PC da unidade deu sinal nesse meio-tempo, ou de 5 dias sem ter com quem comparar (`src/licenses.js`).

## Elevação de privilégios (serviço ou UAC)

Com o **serviço instalado**, a interface envia o pedido pelo canal local `WPSupportTools.Service` e o
serviço (conta de sistema) executa — sem senha. O serviço só aceita etapas de administrador de sequências
do catálogo, com as informações que a sequência permite (mesma validação descrita abaixo).
Sem o serviço (ou se ele não responder), vale o fluxo pelo UAC:

1. A interface abre **sem** privilégios de administrador (`asInvoker` em `app.manifest`).
2. Ao chegar a etapas administrativas, o app inicia **o próprio executável**
   com o verbo `runas`. O Windows mostra o aviso do UAC.
3. O processo elevado recebe somente `--worker --sequence printing.fix --steps 1,2,3 --pipe <nome> --parent <pid>`.
   Ele só aceita sequências do `SequenceCatalog` e só etapas que exigem administrador:
   **não existe forma de passar um comando**.
4. A comunicação é por *named pipe* local com nome aleatório. Os dois lados conferem o PID um do outro
   (`GetNamedPipeClientProcessId` / `GetNamedPipeServerProcessId`).
5. Se o usuário recusar o UAC, nada é executado e a tela informa que a permissão é necessária.

Recomendações de implantação:
- Instalar em `C:\Program Files\WP Support Tools\` (pasta que usuários comuns não podem alterar).
- **Assinar o executável** com o certificado de assinatura de código da WP, para o UAC mostrar
  "Editor verificado: Grupo WP" e o SmartScreen não bloquear.

## Log

- Local: `%LOCALAPPDATA%\WPSupportTools\Logs\wpst-AAAAMMDD.log` (um arquivo por dia).
- Registra: data/hora, versão, cada etapa (ID, nome, resultado), mensagem de erro, retorno do usuário.
- Não registra nome de usuário, nome do computador, nomes de documentos nem dados pessoais.
- "Pasta de logs", em "Mais opções".

Exemplo:

```
[2026-10-20 10:41:03] [INFO ] Início: printing.fix — Corrigindo problema de impressão… (WP Support Tools v0.2.0; ...)
[2026-10-20 10:41:03] [INFO ] Fila de impressão: 2 documento(s) na fila (Samsung M408x Series: 2 (Error, Printing)); com erro: 1.
[2026-10-20 10:41:03] [INFO ] Etapa 1/7 [printing.check-queue] Verificando fila de impressão: OK — Fila travada (1 documento(s) com erro).
[2026-10-20 10:41:09] [INFO ] Etapa 2/7 [printing.cancel-stuck-jobs] Cancelando documentos travados: OK — Documentos cancelados em: Samsung M408x Series.
[2026-10-20 10:41:09] [INFO ] Etapa 3/7 [printing.stop-spooler] Parando serviço de impressão: OK — Serviço de impressão parado.
[2026-10-20 10:41:11] [INFO ] Etapa 4/7 [printing.start-spooler] Iniciando serviço de impressão: OK — Serviço de impressão iniciado.
[2026-10-20 10:41:11] [INFO ] Etapa 5/7 [printing.recheck-queue] Conferindo se a fila destravou: OK — Fila destravada.
```

## Chamar suporte pelo WhatsApp (v0.9.4)

"Não funcionou, chamar o suporte", a tela de falha e a resposta vermelha abrem o WhatsApp Web da funcionária na conversa
do suporte, com a mensagem escrita (`SupportRequest`): unidade, problema, como terminou a correção, código do PC (o do
painel), ID do RustDesk, versão e hora. O app **não envia**: ela confere e aperta enviar. Sem senha, licença nem usuário
(`LogRedactor`). O número é o segredo `WPST_WHATSAPP` do GitHub, com DDD; sem ele o botão não aparece. Como o .exe é
público, o número pode ser visto por quem abrir o arquivo.

O app usa o WhatsApp que a pessoa já usa, em vez de abrir outro (`WhatsAppWindow.cs`; refeito na v0.9.12). Com mais de um
aberto, vale o que está na frente dos outros:

- **Programa da Microsoft Store:** recebe `whatsapp://send?...` na janela que já existe.
- **Instalado pelo navegador (Chrome ou Edge):** a janela dele é fechada e reaberta já na conversa, no mesmo perfil, então
  continua conectado. Com ela aberta, o WhatsApp Web ignora links de mensagem (só aproveita os de chamada), e a barra de
  endereço dela não aceita texto. Espera até 20 s ela fechar: antes desistia em 4 s e abria um segundo no navegador padrão.
- **Aba do Chrome ou do Edge:** troca o endereço dessa aba.
- **Se não der:** abre uma aba no mesmo navegador e perfil, onde já está conectado; nunca em outro navegador.
- **Fechado:** abre onde foi usado por último (`WhatsAppPlaces`: só nomes e datas de pastas do Chrome, do Edge, do Firefox e
  do programa da Store). Se foi no Firefox, ou se não achou nada, usa o navegador padrão.

O código do WhatsApp instalado muda conforme a versão do site, e o Chrome encurta esse código na identificação da janela:
por isso ele é lido da pasta do perfil. O log diz qual caso foi e quanto demorou.

## Visual (v0.9.6)

Cores do Grupo WP e fonte Plus Jakarta Sans, dentro do `.exe`. Os modos claro e escuro têm as mesmas chaves em
`Themes/Light.xaml` e `Themes/Dark.xaml`; quem usa cor usa `DynamicResource`. Segue o Windows até alguém escolher em
"Mais opções" (fica em `%LOCALAPPDATA%\WPSupportTools\aparencia.txt`). A Área do técnico é sempre clara.

## Unidade e painel de resultados

**Primeiro acesso:** o app pergunta o **laboratório** (Santa Helena, Widal ou Endocrimeta — lista fixa em
`UnitInfo.Laboratories`) e o **nome da unidade** (digitado). O nome é padronizado ("menino   DEUS" → "Menino Deus")
e guardado em `%ProgramData%\WPSupportTools\unidade.json` (vale para todos os usuários do PC; se não der para
gravar lá, fica em `%LOCALAPPDATA%`). Aparece no cabeçalho; "Alterar unidade" fica em "Mais opções".

**Registros de uso** (para o painel): a cada atendimento o app guarda até dois registros, com o mesmo `atendimento_id`:

| Campo | Exemplo | Observação |
|---|---|---|
| `tipo` | `execucao` / `retorno` | execução terminou / funcionária respondeu |
| `resultado` | `concluido`, `falhou`, `sem_permissao`, `simulado` | só em `execucao` |
| `etapa_com_falha` | `labels.locate` | só quando falhou |
| `resolvido` | `true` / `false` | só em `retorno` ("Funcionou" / "Não funcionou") |
| `laboratorio`, `unidade` | `Widal`, `Menino Deus` | preenchidos no primeiro acesso |
| `pc_id` | `3f2a…` (16 caracteres) | resumo do MachineGuid — conta PCs, não identifica o nome do PC |
| `sequencia`, `versao`, `ocorrido_em`, `id` | | |
| `log` | linhas do atendimento | **só** em `execucao` com `falhou`/`sem_permissao` ou `retorno` com `resolvido = false` (v0.7.3) |

**Não vai:** nome de usuário, nome do computador, nomes de documentos. O `log` (só nas falhas) é limpo antes de sair do PC
(`LogRedactor`): sai a licença do UniLab, usuários RDP/UniLab e o nome do usuário do Windows nos caminhos; senha e token
nunca entram no log. Limite de 16000 caracteres (começo e fim). Se o banco ainda não tiver o campo `log`
(migração `20261123000000_log_das_falhas.sql` do painel), o registro é reenviado sem ele.

Os registros ficam em `%LOCALAPPDATA%\WPSupportTools\Uso\Pendentes\` e são enviados quando o painel estiver
configurado (`TelemetryConstants.Endpoint`/`PublicKey`). **Desde a v0.6.1 vão para o Supabase** (projeto `wp-support-tools`; painel em https://wp-support-tools-painel.vercel.app); os
guardados nos últimos 90 dias também são enviados. Sem internet, tentam de novo na próxima abertura.

**Como o painel conta:** atendimento com `resultado = falhou` → foi para o suporte; `concluido` + retorno
`resolvido = true` → resolvido pelo app; `concluido` + `resolvido = false` → foi para o suporte;
`concluido` sem retorno → sem resposta.

## Internet

- **Interface:** envia os registros de uso acima para o painel (quando configurado). O botão de
  computador lento também acessa os endereços de teste descritos na seção do teste da internet, sem enviar dados do PC.
- **Serviço** (só no PC instalado): consulta e baixa atualizações do GitHub (`latest.json` e o `.exe` do release
  "unidades") — autorizado pelo suporte.
- Logs nunca são enviados.

## Instalação nas unidades e atualização automática

Guia completo: **[docs/instalacao-e-atualizacao.md](docs/instalacao-e-atualizacao.md)**.

- O técnico instala uma vez por PC ("Instalar neste computador", no rodapé): programa em Program Files,
  atalho e o **serviço do Windows**, que faz as etapas de administrador **sem pedir senha**.
- Versões de teste: https://github.com/grupowp-ti/wp-support-tools/releases/latest
- As unidades só recebem o que for aprovado no botão **Actions → "Publicar para as unidades"**,
  assinado com a chave da WP; o serviço procura a cada 10 min (até a v0.9.2, a cada 6 h),
  confere a assinatura e deixa a versão nova pronta ao lado do programa. A janela aberta mostra "Nova atualização
  disponível"; ao fechar e abrir, ou em "Atualizar agora", já abre a versão nova. Sem reiniciar o PC.
  O serviço nunca troca o arquivo com uma janela em uso (`UpdateHandover`): o .exe é um arquivo único, e a janela
  antiga daria erro ao ler bibliotecas do arquivo trocado. Janela esquecida aberta por 15 min se atualiza sozinha,
  minimizada.
- Sem o serviço instalado, o app continua funcionando e pede a permissão pelo UAC, como antes.

## Compilar, testar e gerar o .exe (desenvolvimento)

Pré-requisito (somente na máquina de desenvolvimento): [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet test                                  # testes automatizados
dotnet run --project src\WPSupportTools.App  # abrir o app (Windows)
powershell -File build\publish.ps1           # gera publish\win-x64\WPSupportTools.exe
```

O `.exe` gerado é *self-contained* (≈62 MB) e roda em Windows 10/11 x64 sem instalar o .NET.
O GitHub também gera o `.exe` automaticamente a cada envio (`.github/workflows/build.yml`).

## Como um procedimento real será implementado

Cada etapa é uma classe que implementa `IProcedure` (ver `Modules/Printing/Correction/Procedures/`):

```csharp
public sealed class StopPrintSpoolerProcedure : IProcedure
{
    public string Id => "printing.stop-spooler";
    public string DisplayName => "Parando serviço de impressão";
    public bool RequiresElevation => true;

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken ct)
    {
        // 1. Validar que o alvo existe e é o esperado (se não for: retornar falha, sem alternativas).
        // 2. Executar somente o comando autorizado.
        // 3. Confirmar o resultado e retornar Ok/Fail com mensagem clara.
    }
}
```

O que o programa **nunca** faz: instalar/remover programas, alterar drivers, rede ou registro sem
autorização explícita, apagar arquivos fora das pastas autorizadas, executar comandos arbitrários,
tentar soluções extras automaticamente, acessar outros computadores ou enviar dados para fora.
