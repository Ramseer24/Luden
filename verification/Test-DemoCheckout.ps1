$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$testDirectory = Join-Path $root ('.local/checkout-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testDirectory | Out-Null
$snapshot = Get-Content (Join-Path $root '.local/database/database.json') -Raw | ConvertFrom-Json
@{ products = $snapshot.products; regions = $snapshot.regions; files = $snapshot.files; users = @{} } |
    ConvertTo-Json -Depth 40 | Set-Content (Join-Path $testDirectory 'database.json')
$base = 'http://127.0.0.1:5196/api'
$results = [Collections.Generic.List[string]]::new()
$server = $null

function Start-TestApi
{
    $script:server = Start-Process -FilePath (Get-Command dotnet).Source -ArgumentList @('bin/Release/net9.0/LudenWebAPI.dll', '--urls', 'http://127.0.0.1:5196') -WorkingDirectory $root -WindowStyle Hidden -Environment @{ LUDEN_LOCAL_DATA_DIRECTORY = $testDirectory; ASPNETCORE_ENVIRONMENT = 'Production'; DOTNET_ENVIRONMENT = 'Production' } -RedirectStandardOutput (Join-Path $testDirectory 'stdout.log') -RedirectStandardError (Join-Path $testDirectory 'stderr.log') -PassThru
    for ($q = 0; $q -lt 50; $q++)
    {
        if ($server.HasExited) { throw 'Test API exited.' }
        try { if ((Invoke-RestMethod 'http://127.0.0.1:5196/health' -TimeoutSec 1).status -eq 'ok') { return } } catch { }
        Start-Sleep -Milliseconds 200
    }
    throw 'Test API did not start.'
}

function Check($condition, $name)
{
    if (!$condition) { throw "FAILED: $name" }
    $results.Add($name)
}

try
{
    Start-TestApi
    $email = 'checkout.' + [Guid]::NewGuid().ToString('N') + '@luden.test'
    $password = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(24)) + 'aA1!'
    Invoke-RestMethod ($base + '/Authorization/register') -Method Post -ContentType application/json -Body (@{email=$email;name='Checkout QA';password=$password} | ConvertTo-Json) | Out-Null
    $login = Invoke-RestMethod ($base + '/Authorization/login') -Method Post -ContentType application/json -Body (@{email=$email;password=$password} | ConvertTo-Json)
    $auth = @{Authorization='Bearer '+$login.token}
    $products = Invoke-RestMethod ($base + '/Product')
    $product = $products[0]
    $body = @{requestId=[Guid]::NewGuid().ToString();items=@(@{productId=$product.id;quantity=2});bonusPointsUsed=0} | ConvertTo-Json -Depth 5
    $anonymous = Invoke-WebRequest ($base+'/checkout/demo') -Method Post -ContentType application/json -Body $body -SkipHttpErrorCheck
    Check ($anonymous.StatusCode -eq 401) 'Anonymous checkout requires an account'
    $purchase = Invoke-RestMethod ($base+'/checkout/demo') -Method Post -Headers $auth -ContentType application/json -Body $body
    Check ($purchase.status -eq 'Paid') 'One request completes purchase without a payment gateway'
    $library = @(Invoke-RestMethod ($base+'/User/products') -Headers $auth)
    Check ($library.Count -eq 1 -and $library[0].id -eq $product.id) 'Purchased game immediately appears in the library'
    Check ($library[0].licenses.Count -eq 1 -and $library[0].licenses[0].licenseKey.StartsWith('DEMO-')) 'Only one copy receives a local demo key'
    $orders = @(Invoke-RestMethod ($base+'/Bill/user') -Headers $auth)
    $expected = [decimal]::Round([decimal]$product.price * (1-[decimal]$product.discountPercentage/100),2,[MidpointRounding]::AwayFromZero)
    Check ($orders.Count -eq 1 -and $orders[0].totalAmount -eq $expected) 'Paid history uses the discounted price of one copy'
    $retry = Invoke-RestMethod ($base+'/checkout/demo') -Method Post -Headers $auth -ContentType application/json -Body $body
    Check ($retry.billId -eq $purchase.billId -and @(Invoke-RestMethod ($base+'/Bill/user') -Headers $auth).Count -eq 1) 'Retrying the same request does not duplicate an order'
    $before = (Get-FileHash (Join-Path $testDirectory 'database.json')).Hash
    $invalid = @{requestId=[Guid]::NewGuid().ToString();items=@(@{productId=$product.id;quantity=1},@{productId=999999;quantity=1})} | ConvertTo-Json -Depth 5
    $response = Invoke-WebRequest ($base+'/checkout/demo') -Method Post -Headers $auth -ContentType application/json -Body $invalid -SkipHttpErrorCheck
    Check ($response.StatusCode -eq 400 -and (Get-FileHash (Join-Path $testDirectory 'database.json')).Hash -eq $before) 'A stale cart cannot leave a partial order or bonus update'
    $storedProfile = Invoke-RestMethod ($base+'/User/profile') -Headers $auth
    Stop-Process -Id $server.Id
    $server.WaitForExit()
    Start-TestApi
    $library = @(Invoke-RestMethod ($base+'/User/products') -Headers $auth)
    Check ($library.Count -eq 1 -and $library[0].licenses.Count -eq 1) 'Purchase and its key survive an API restart'
    $retry = Invoke-RestMethod ($base+'/checkout/demo') -Method Post -Headers $auth -ContentType application/json -Body $body
    $profileAfter = Invoke-RestMethod ($base+'/User/profile') -Headers $auth
    Check ($retry.billId -eq $purchase.billId -and $profileAfter.bonusPoints -eq $storedProfile.bonusPoints) 'Retry after restart cannot duplicate bonus rewards'
    $results | ConvertTo-Json | Set-Content (Join-Path $root '.local/demo-checkout-results.json')
    Write-Output ('Demo checkout checks passed: ' + $results.Count)
}
finally
{
    if ($server -and !$server.HasExited) { Stop-Process -Id $server.Id }
}
