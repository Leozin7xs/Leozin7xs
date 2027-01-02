# Guarda no GitHub os dois segredos da Área do técnico. Rode no computador de quem cuida do app.
#   1. WPST_SENHA_TECNICO  a senha que o técnico digita para abrir a Área do técnico (perguntada aqui, não aparece na tela)
#   2. WPST_RUSTDESK       o servidor do RustDesk, lido do RustDesk já configurado NESTE computador
# Nada é mostrado na tela nem gravado em arquivo. Depois, gere a versão de novo para valer.
param([string]$Repositorio = 'grupowp-ti/wp-support-tools')

$ErrorActionPreference = 'Stop'
$OutputEncoding = New-Object System.Text.UTF8Encoding($false)   # acentos chegam certos ao gh

function Read-Secret([string]$Pergunta) {
    $segura = Read-Host $Pergunta -AsSecureString
    (New-Object System.Management.Automation.PSCredential('x', $segura)).GetNetworkCredential().Password
}

function Save-Secret([string]$Nome, [string]$Valor) {
    $Valor | gh secret set $Nome --repo $Repositorio
    if ($LASTEXITCODE -ne 0) { throw "O GitHub não aceitou o segredo $Nome. Confira com: gh auth status" }
}

# --- Senha da Área do técnico ---
$senha = Read-Secret 'Senha da Área do técnico (12 letras ou mais; Enter = não mudar)'
if ($senha) {
    if ($senha.Length -lt 12) { throw 'Muito curta. O programa é público na internet: use 12 caracteres ou mais (uma frase serve).' }
    if ($senha -cne $senha.Trim()) { throw 'A senha não pode começar nem terminar com espaço.' }
    if ($senha -cne (Read-Secret 'Digite de novo')) { throw 'As duas senhas não são iguais. Nada foi gravado.' }
    Save-Secret 'WPST_SENHA_TECNICO' $senha
}

# --- Servidor do RustDesk ---
$arquivo = Join-Path $env:APPDATA 'RustDesk\config\RustDesk2.toml'
if (-not (Test-Path $arquivo)) {
    Write-Warning 'Este computador não tem o RustDesk configurado: o servidor não foi enviado.'
    return
}
$texto = Get-Content $arquivo -Encoding UTF8
function Read-Option([string]$Nome) {
    foreach ($linha in $texto) {
        if ($linha -match ('^\s*[''"]?' + [regex]::Escape($Nome) + '[''"]?\s*=\s*[''"](.*)[''"]\s*$')) { return $Matches[1] }
    }
    return ''
}
$servidor = [ordered]@{
    host  = Read-Option 'custom-rendezvous-server'
    relay = Read-Option 'relay-server'
    api   = Read-Option 'api-server'
    key   = Read-Option 'key'
}
if (-not $servidor.host -or -not $servidor.key) {
    Write-Warning 'O RustDesk deste computador está sem servidor ou sem chave: o servidor não foi enviado.'
    return
}
Save-Secret 'WPST_RUSTDESK' ([Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($servidor | ConvertTo-Json -Compress))))
Write-Host 'Pronto. O servidor do RustDesk foi guardado no GitHub.'
