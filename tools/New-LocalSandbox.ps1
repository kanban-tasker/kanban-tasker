# Run once from the repository root with PowerShell 7, Docker and a private working directory.
param([switch]$Compose, [switch]$Azurite)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$root = Join-Path (Resolve-Path "$PSScriptRoot/..") '.community'
$settings = "$PSScriptRoot/../src/KanbanTasker.Api/appsettings.Local.json"
if ($Compose) {
    $root = Join-Path $root 'compose'
    $settings = "$root/appsettings.Local.json"
    if (Test-Path $root) { throw 'Reuse the existing Compose installation or choose a clean checkout.' }
}
if ((Test-Path $settings) -or (Test-Path "$root/realm.json")) { throw 'Existing installation. Refusing to replace credentials.' }
if (!$Compose) {
    $names = @(docker ps -a --format '{{.Names}}')
    $volumes = @(docker volume ls --format '{{.Name}}')
    foreach ($name in 'boards-local-db','boards-local-id','boards-local-blob') {
        if ($names -contains $name -or $volumes -contains $name) { throw "Sandbox name $name is already in use. Inspect it before proceeding." }
    }
    if ($env:POSTGRES_PASSWORD -or $env:AZURITE_ACCOUNTS) { throw 'Run this in a dedicated shell without preset database or storage credentials.' }
}
New-Item -ItemType Directory -Force $root | Out-Null
function New-RandomKey { [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)) }
$storage = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
$origin = 'http://127.0.0.1:51472'
$api = 'http://127.0.0.1:51470'
$issuer = 'http://127.0.0.1:51471/realms/boards'
$users = foreach ($name in 'owner','member','denied') {
    @{ id=[guid]::NewGuid().ToString(); username=$name; firstName=$name; lastName='Demo'; email="$name@example.invalid"; enabled=$true; emailVerified=$true
       credentials=@(@{type='password'; value=New-RandomKey; temporary=$false}) }
}
@{ realm='boards'; enabled=$true; sslRequired='none'; users=$users
   clients=@(@{clientId='boards'; enabled=$true; publicClient=$true; standardFlowEnabled=$true; directAccessGrantsEnabled=$false
              redirectUris=@("$api/signin-oidc"); attributes=@{'pkce.code.challenge.method'='S256'}})
} | ConvertTo-Json -Depth 10 | Set-Content "$root/realm.json"
$databasePassword = New-RandomKey
$config = @{
    Installation=@{Profile='SelfHosted'}
    Database=@{Provider='Postgres'}
    ConnectionStrings=@{Postgres="Host=127.0.0.1;Port=51473;Database=boards;Username=postgres;Password=$databasePassword"}
    Authentication=@{
        Oidc=@{Authority=$issuer; ClientId='boards'; ApiOrigin=$api; WebOrigin=$origin}
        EnvironmentAccess=@{Mode='EmailAllowlist';AllowedEmails=@('owner@example.invalid','member@example.invalid')}
        BrowserSessions=@{CsrfSigningKey=New-RandomKey;DevelopmentCookieName='boards_community_dev'}
        KanbanTokens=@{SigningKey=New-RandomKey}
    }
    DataProtection=@{KeyDirectory="$root/keys";ApplicationName='Boards.Community'}
    Cors=@{AllowedOrigins=@($origin)}
    Billing=@{Enabled=$false}
    Email=@{Enabled=$false}
    Features=@{AiEnabled=$false; AttachmentsEnabled=$true; McpEnabled=$false}
    Limits=@{MaxWorkspaces=0;MaxAttachmentSizeMB=100;StorageQuotaGB=25}
    Attachments=@{ Provider='AzureBlob';ConnectionString="DefaultEndpointsProtocol=http;AccountName=boards;AccountKey=$storage;BlobEndpoint=http://127.0.0.1:51474/boards;";Container='boards';ConfigureCorsOnStartup=$true;CorsAllowedOrigins=@($origin) }
}
if ($Compose) {
    $config.ConnectionStrings.Postgres = "Host=db;Database=boards;Username=postgres;Password=$databasePassword"
    $config.DataProtection.KeyDirectory = '/state/keys'
    if ($Azurite) {
        Set-Content "$root/azurite.env" "AZURITE_ACCOUNTS=boards:$storage"
    } else {
        $config.Attachments = @{ Provider='LocalFileSystem'; Root='/state/files' }
    }
    Set-Content "$root/postgres" $databasePassword -NoNewline
}
$config | ConvertTo-Json -Depth 10 | Set-Content $settings
if ($Compose) { return }
try {
    $env:POSTGRES_PASSWORD = $databasePassword
    docker run -d --name boards-local-db -p 127.0.0.1:51473:5432 -e POSTGRES_PASSWORD -e POSTGRES_DB=boards -v boards-local-db:/var/lib/postgresql postgres:18
} finally { Remove-Item Env:POSTGRES_PASSWORD }
docker run -d --name boards-local-id -p 127.0.0.1:51471:8080 --mount "type=bind,source=$root/realm.json,target=/opt/keycloak/data/import/boards-realm.json,readonly" quay.io/keycloak/keycloak:26.5.5 start-dev --import-realm
$env:AZURITE_ACCOUNTS = "boards:$storage"
try { docker run -d --name boards-local-blob -e AZURITE_ACCOUNTS -p 127.0.0.1:51474:10000 -v boards-local-blob:/data mcr.microsoft.com/azure-storage/azurite:3.36.0 azurite-blob --blobHost 0.0.0.0 --location /data --skipApiVersionCheck } finally { Remove-Item Env:AZURITE_ACCOUNTS }
