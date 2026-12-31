# Run from the API root after starting the disposable billing-demo service.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$folder = "$PSScriptRoot/../.community/compose"
$config = Get-Content "$folder/appsettings.Local.json" -Raw | ConvertFrom-Json -AsHashtable
if ($config.Installation.Profile -ne 'SelfHosted') { throw 'Expected the disposable sandbox.' }
$client = docker compose -f compose.yaml -f compose/billing.yaml exec -T billing-demo cat /build/.local/boards.json | ConvertFrom-Json
if (!$client.clientId -or !$client.secret -or !$client.scope) { throw 'Missing demo identity.' }
$config.Installation.Profile = 'SelfHostedWithBilling'
$config.Billing = @{
    Enabled=$true; ProductCode='example_boards'; BaseUrl='http://127.0.0.1:51477'
    ClientId=$client.clientId; ClientSecret=$client.secret; Scope=$client.scope
    ReturnEnvironment='Development'
    ReturnDestinations=@{Development=@('http://127.0.0.1:51472/account')}
}
$config | ConvertTo-Json -Depth 10 | Set-Content "$folder/connected.json"
