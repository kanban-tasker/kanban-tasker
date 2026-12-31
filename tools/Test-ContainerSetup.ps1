#requires -Version 7.4
# Validate the Compose models without starting services. -ProbeBuild uses only synthetic files.
param([switch]$ProbeBuild)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($env:COMPOSE_PROFILES) { throw 'Use a dedicated terminal with COMPOSE_PROFILES unset.' }

function Get-SandboxServices {
    param([string[]]$Overrides, [switch]$Admin)
    $options = @('-f', 'compose.yaml')
    foreach ($name in $Overrides) { $options += '-f', "compose/$name.yaml" }
    if ($Admin) { $options += '--profile', 'admin' }
    $model = docker compose -p boards-check @options config --format json |
        ConvertFrom-Json -AsHashtable
    foreach ($service in $model.services.Values) {
        foreach ($port in $service.ports) {
            if ($port.host_ip -ne '127.0.0.1') { throw 'A sandbox port is exposed outside loopback.' }
        }
    }
    return $model.services
}

function Assert-SettingsMount($Api, $Expected) {
    $mount = @($Api.volumes | Where-Object target -eq '/app/appsettings.Local.json')
    if ($mount.Count -ne 1 -or !$mount[0].read_only -or (Split-Path $mount[0].source -Leaf) -cne $Expected) {
        throw "Expected one read-only mount from $Expected"
    }
}

$source = Split-Path $PSScriptRoot -Parent
$work = [IO.Directory]::CreateTempSubdirectory('boards-compose-')
Push-Location -LiteralPath $work.FullName
try {
    Copy-Item -LiteralPath "$source/compose.yaml" -Destination .
    New-Item -ItemType Directory -Path compose | Out-Null
    foreach ($overlay in 'azurite', 'billing', 'explicit', 'providers') {
        Copy-Item -LiteralPath "$source/compose/$overlay.yaml" -Destination compose
    }
    $base = Get-SandboxServices
    if (($base.Keys | Sort-Object) -join ',' -ne 'api,db,identity,web' -or
        $base.api.depends_on.identity.condition -ne 'service_healthy') { throw 'Unexpected default stack.' }
    Assert-SettingsMount $base.api 'appsettings.Local.json'

    $withAdmin = Get-SandboxServices -Admin
    if (!$withAdmin.admin -or $withAdmin.Count -ne 5) { throw 'Admin must be opt-in.' }

    $direct = Get-SandboxServices -Overrides providers
    if (($direct.Keys | Sort-Object) -join ',' -ne 'api,db,web' -or $direct.api.network_mode -or
        $direct.api.depends_on.identity -or $direct.web.build.args.BOARDS_SIGN_IN_MODE -ne 'direct') {
        throw 'Direct sign-in must run without the demo identity service.'
    }
    Assert-SettingsMount $direct.api 'providers.json'

    $connected = Get-SandboxServices -Overrides billing
    if ($connected.api.depends_on.'billing-demo'.condition -ne 'service_healthy') {
        throw 'Wait for the disposable Billing catalog.'
    }
    Assert-SettingsMount $connected.api 'connected.json'
    # Compose 2.38 reads required env files even with --no-env-resolution.
    # Verify the overlay's path using only a marker in the temporary project.
    New-Item -ItemType Directory -Path .community/compose | Out-Null
    Set-Content -LiteralPath .community/compose/azurite.env -Value 'BOARDS_AZURITE_PROBE=fixture'
    $storage = Get-SandboxServices -Overrides azurite, explicit
    if ($storage.azurite.environment.BOARDS_AZURITE_PROBE -cne 'fixture') { throw 'Azurite must load its env file.' }
    if ($storage.api.depends_on.azurite.condition -ne 'service_healthy' -or
        $storage.api.environment.Runtime__Migrations -ne 'Explicit') { throw 'Invalid storage or migration override.' }
    Write-Output 'Compose checks passed.'

    if ($ProbeBuild) {
        # The Dockerfile-specific ignore file wins over the one at the context root.
        New-Item -ItemType Directory -Path community, src, src/Api/Properties, src/Windows | Out-Null
        Copy-Item -LiteralPath "$source/community/Dockerfile.dockerignore" -Destination community
        Set-Content community/Dockerfile @('FROM scratch', 'COPY src /src/')
        foreach ($path in 'KanbanTasker.Local.props', 'KanbanTasker.Local.targets', 'Api/Properties/launchSettings.json',
            'Windows/App.csproj.user', 'Windows/Package.StoreAssociation.xml', 'Api/appsettings.Local.json',
            'Api/.env.local', 'Api/Signing.pfx', 'Api/Publish.pubxml', 'Api/Program.cs') {
            Set-Content -LiteralPath "src/$path" -Value 'synthetic'
        }
        docker build --network=none --output=type=local,dest=./result -f community/Dockerfile .
        $files = @(Get-ChildItem -LiteralPath result -File -Recurse -Force)
        if ($files.Count -ne 1 -or !(Test-Path -LiteralPath result/src/Api/Program.cs -PathType Leaf)) {
            throw 'The API build context must contain source and exclude workstation settings.'
        }
        Write-Output 'Docker ignore check passed.'
    }
} finally {
    Pop-Location
    if ($work.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath())) -and
        $work.Name.StartsWith('boards-compose-') -and !$work.LinkType) {
        Remove-Item -LiteralPath $work.FullName -Force -Recurse
    }
}
