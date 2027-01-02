# Instalação nas unidades e atualização automática

## Como funciona

```
Você testa a versão nova  ──►  botão "Publicar para as unidades"  ──►  unidades se atualizam sozinhas (em minutos)
   (releases/latest)              (assina com a chave da WP)              (serviço confere a assinatura)
```

- **Instalado em cada PC (uma vez, pelo técnico):** o programa em `C:\Program Files\WP Support Tools`,
  atalho na área de trabalho e o **serviço "WP Support Tools"**.
- **O serviço** faz as etapas de administrador (limpar fila, reiniciar spooler) **sem pedir senha** e
  verifica atualizações ao iniciar e a cada 10 minutos (até a v0.9.2, a cada 6 horas).
- **Só vai para as unidades o que você publicar** pelo botão. As versões geradas a cada mudança no código
  ficam em `releases/latest` só para teste.
- **Internet:** o serviço apenas consulta e baixa do GitHub. Não envia log, nome do PC nem dados.
- **Segurança:** a atualização só é instalada se a assinatura conferir com a chave da WP embutida no
  programa, e se o arquivo baixado bater com o tamanho, o SHA-256 e a versão publicados.
  **Ative a verificação em duas etapas na conta do GitHub** — quem controla a conta controla as atualizações.

## 1. Configurar a chave de atualização (uma vez só)

Precisa ser feito **antes** de instalar nas unidades: só as versões geradas depois disso conseguem
se atualizar sozinhas.

1. No seu PC, abra o **Windows PowerShell** e cole:

   ```powershell
   $rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider 3072
   $rsa.PersistKeyInCsp = $false
   Set-Clipboard -Value $rsa.ToXmlString($true)
   "Chave copiada. Cole no GitHub agora (não mostre nem envie para ninguém)."
   ```

   A chave vai para a área de transferência, sem aparecer na tela.
2. No GitHub: repositório → **Settings** → **Secrets and variables** → **Actions** →
   **New repository secret**. Nome: `WPST_UPDATE_KEY`. Valor: cole (Ctrl+V). **Add secret**.
3. **Guarde uma cópia** da chave num cofre de senhas da TI (cole lá também). Se ela se perder, as
   unidades já instaladas não aceitam versões assinadas com uma chave nova e precisam ser reinstaladas.
4. Limpe a área de transferência: `Set-Clipboard -Value " "`.
5. Gere a versão de novo com a chave: aba **Actions** → **Gerar WPSupportTools.exe** → **Run workflow**.

> Nunca cole essa chave em chat, e-mail ou arquivo do repositório. O repositório é público.

## 1b. Senha do servidor do TSPrint (uma vez só)

O app configura sozinho o TSPrint que estiver desconfigurado, inclusive a senha do servidor. A senha fica num
segredo do GitHub (`WPST_TSPRINT_TOKEN`) e entra no `.exe` só na compilação do GitHub, nunca no código.

1. Num PC com o TSPrint **já configurado e funcionando** (servidor Compartilhado, senha da WP), abra o
   **Windows PowerShell** e cole (a senha não aparece na tela; é enviada direto ao GitHub):

   ```powershell
   $g = (Get-Content 'C:\Rede_Unilab\TSPrint\conf\geral_cnf.data' -Raw -Encoding UTF8).TrimStart([char]0xFEFF) | ConvertFrom-Json
   gh secret set WPST_TSPRINT_TOKEN --repo grupowp-ti/wp-support-tools --body $g.token
   ```

   Sem o GitHub CLI (`gh`): rode só a 1ª linha e depois `Set-Clipboard -Value $g.token`, e cole em
   Settings → Secrets and variables → Actions → New repository secret, nome `WPST_TSPRINT_TOKEN`.
2. Gere a versão de novo: aba **Actions** → **Gerar WPSupportTools.exe** → **Run workflow**.

> O `.exe` é público: quem o extrair consegue a senha (decisão da WP). Se a senha do servidor mudar,
> repita o passo 1 com um PC já atualizado e gere a versão de novo.

## 1c. Senha da Área do técnico e servidor do RustDesk (uma vez só)

No computador de quem cuida do app, com o RustDesk já configurado, abra o PowerShell na pasta do projeto e rode:

```powershell
powershell -ExecutionPolicy Bypass -File tools\configurar-segredos.ps1
```

Ele pergunta a senha (12 caracteres ou mais; não aparece na tela) e lê o servidor do RustDesk deste computador. Os dois
vão direto para os segredos do GitHub (`WPST_SENHA_TECNICO` e `WPST_RUSTDESK`). Depois gere a versão de novo: aba
**Actions** → **Gerar WPSupportTools.exe** → **Run workflow**.

> Para trocar a senha, rode de novo e publique a versão nova: os computadores só mudam ao se atualizarem.
> Endereço e chave pública do servidor RustDesk ficam dentro do `.exe` público. A senha do técnico, não: só o resumo.

## 2. Instalar num computador (técnico, uma vez por PC)

1. Baixe o `.exe` de teste aprovado: https://github.com/grupowp-ti/wp-support-tools/releases/latest
   (ou do release **unidades**, depois da primeira publicação).
2. Abra o `.exe` (pelo LDesk/Hashdesk, se for remoto) e clique em **"Instalar neste computador"**,
   no rodapé.
3. Digite a senha de administrador **uma vez** quando o Windows pedir.
4. Pronto: atalho na área de trabalho, serviço rodando. O link "Instalar neste computador"
   some do rodapé: é o sinal de que está instalado e se atualiza sozinho.

Para reinstalar/atualizar a instalação à mão, repita os passos com um `.exe` mais novo.
Log da instalação e do serviço: `C:\ProgramData\WPSupportTools\Logs\` (`instalacao-*.log`, `servico-*.log`).

**Remover:** abra o PowerShell como administrador e rode
`& "C:\Program Files\WP Support Tools\WPSupportTools.exe" --uninstall` (remove o serviço e os atalhos;
a pasta pode ser apagada depois).

## 3. Publicar uma versão para as unidades

1. Teste a versão nova no seu PC (`releases/latest`).
2. Aba **Actions** → **Publicar para as unidades** → **Run workflow** → (deixe a versão em branco para a
   atual, ou digite a testada, ex.: `0.5.0`) → **Run workflow**.
3. O workflow pega **exatamente o mesmo `.exe` que você testou**, assina e publica no release
   **unidades**. Em cerca de 10 minutos, quem está com o aplicativo aberto vê "Nova atualização disponível": é só
   fechar e abrir, sem reiniciar o PC. Com o aplicativo fechado, a troca é automática. Nunca no meio de uma
   manutenção. Quem ainda está na v0.9.2 ou anterior leva até 6 horas.

Se aparecer "gerada com outra chave (ou sem chave)", gere a versão de novo (passo 1.5), teste e publique.
