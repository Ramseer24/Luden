#Requires -Version 7.0
param([switch]$FromFirebase)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
New-Item -ItemType Directory -Force .local/database | Out-Null
$databasePath = Join-Path $PSScriptRoot '.local/database/database.json'
if (Test-Path -LiteralPath $databasePath)
{
    Write-Output 'Local database already exists; existing data was preserved.'
    return
}

$database = @{
    products = @{
        '1' = @{ Id = 1; Name = 'Lantern Vale'; Description = 'Explore a valley of abandoned observatories.'; Price = 249; Currency = 'UAH'; Category = 'Adventure' }
        '2' = @{ Id = 2; Name = 'Circuit Garden'; Description = 'Rebuild a garden by solving circuit puzzles.'; Price = 179; Currency = 'UAH'; Category = 'Puzzle' }
    }
    files = @{}
    regions = @{}
}
$catalogOrigin = 'Local demo catalog'
$sources = @()

if ($FromFirebase)
{
    # Only GET requests are made to the existing Firebase database.
    $configPath = $env:LUDEN_FIREBASE_CONFIG
    if ([string]::IsNullOrWhiteSpace($configPath))
    {
        $configPath = Join-Path $PSScriptRoot '.local/firebase.config.json'
    }
    if (!(Test-Path -LiteralPath $configPath -PathType Leaf))
    {
        throw 'Set LUDEN_FIREBASE_CONFIG or place the private Firebase configuration in .local/firebase.config.json.'
    }
    $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    $base = $config.DatabaseUrl.TrimEnd('/')
    $suffix = '?auth=' + [uri]::EscapeDataString($config.SecretToken)
    foreach ($collection in @('products', 'files', 'regions'))
    {
        $response = Invoke-WebRequest ($base + '/' + $collection + '.json' + $suffix)
        $database[$collection] = $response.Content | ConvertFrom-Json -AsHashtable
        if (!$database[$collection]) { $database[$collection] = @{} }
    }
    $unusedFiles = @($database.files.Keys | Where-Object { $database.files[$_].UserId })
    foreach ($key in $unusedFiles) { $database.files.Remove($key) }

    $catalogOrigin = 'Existing Firebase read-only snapshot'
    $apps = @{ 'silksong' = 1030300; 'resident evil' = 3764200; 'far cry' = 2369390; 'clair obscur' = 1903340; 'battlefield' = 2807960; 'arc raiders' = 1808500 }
    foreach ($product in $database.products.Values)
    {
        foreach ($match in $apps.Keys)
        {
            if (!$product.Name.ToLowerInvariant().Contains($match)) { continue }
            $appId = $apps[$match]
            try
            {
                $details = Invoke-RestMethod ('https://store.steampowered.com/api/appdetails?appids=' + $appId + '&filters=basic')
                $header = $details.$appId.data.header_image
                if ($header -and $product.CoverFileId -and $database.files[$product.CoverFileId.ToString()])
                {
                    $database.files[$product.CoverFileId.ToString()].Path = $header
                    $sources += @{ ProductId = $product.Id; SteamAppId = $appId; CoverSource = $header }
                }
            }
            catch { Write-Warning ('Could not refresh an optional Steam cover for product ' + $product.Id) }
            break
        }
    }
}

# These accounts exist only in the local database, never in Firebase.
$database.users = @{}
$accounts = @()
foreach ($role in @('User', 'Admin'))
{
    $id = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    while ($database.users.ContainsKey($id.ToString())) { $id++ }
    $password = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24)) + 'aA1!'
    $email = 'qa.' + $role.ToLowerInvariant() + '.' + $id + '@luden.test'
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($password))).ToLowerInvariant()
    $database.users[$id.ToString()] = @{ Id = $id; Username = ('QA ' + $role); Email = $email; PasswordHash = $hash; Role = $role; BonusPoints = 0; CreatedAt = [DateTime]::UtcNow.ToString('o') }
    $accounts += @{ id = $id; role = $role; email = $email; password = $password }
}
$accounts | ConvertTo-Json | Set-Content .local/qa-accounts.json
@{ CatalogOrigin = $catalogOrigin; CloudWrites = 0; CapturedOn = [DateTime]::UtcNow.ToString('o'); CoverSources = $sources } | ConvertTo-Json -Depth 10 | Set-Content .local/seed-manifest.json
$database | ConvertTo-Json -Depth 50 | Set-Content ($databasePath + '.tmp')
Move-Item -LiteralPath ($databasePath + '.tmp') -Destination $databasePath
Write-Output 'Local catalog initialized. Test account credentials are saved in .local/qa-accounts.json.'
