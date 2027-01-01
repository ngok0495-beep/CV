param([string]$EnvFile = (Join-Path (Split-Path $PSScriptRoot -Parent) '.env.demo'))

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$stripe = Join-Path $env:LOCALAPPDATA 'BusBookingTools\stripe-cli\stripe.exe'
if (-not (Test-Path -LiteralPath $stripe)) {
    $stripe = (Get-Command stripe -ErrorAction SilentlyContinue).Source
}
if (-not $stripe) { throw 'Stripe CLI is missing. Install Stripe CLI before starting local test checkout.' }
if (-not (Test-Path -LiteralPath $EnvFile)) { throw "Missing local env file: $EnvFile" }
$envText = [System.IO.File]::ReadAllText($EnvFile)
$match = [regex]::Match($envText, '(?m)^STRIPE_TEST_SECRET_KEY=(?<key>[^\r\n]+)$')
if (-not $match.Success -or -not $match.Groups['key'].Value.Trim().StartsWith('sk_test_')) {
    throw 'Add STRIPE_TEST_SECRET_KEY=sk_test_... to the ignored .env.demo file. Never use a live key here.'
}
$env:STRIPE_API_KEY = $match.Groups['key'].Value.Trim().Trim('"', "'")
try {
    $secretOutput = & $stripe listen --print-secret --forward-to 'http://127.0.0.1:8080/payments/webhooks/stripe' 2>&1 | Out-String
    $secretMatch = [regex]::Match($secretOutput, 'whsec_[A-Za-z0-9]+')
    if ($LASTEXITCODE -ne 0 -or -not $secretMatch.Success) { throw 'Stripe CLI could not obtain a test webhook signing secret. Check your test key and CLI login.' }
    $secret = $secretMatch.Value
    foreach ($entry in @(
        @{ Name = 'STRIPE_TEST_WEBHOOK_SECRET'; Value = $secret },
        @{ Name = 'STRIPE_RETURN_BASE_URL'; Value = 'http://127.0.0.1:8080' }
    )) {
        $pattern = '(?m)^' + [regex]::Escape($entry.Name) + '=.*$'
        $line = $entry.Name + '=' + $entry.Value
        if ([regex]::IsMatch($envText, $pattern)) { $envText = [regex]::Replace($envText, $pattern, $line) }
        else { $envText = $envText.TrimEnd("`r", "`n") + "`r`n" + $line + "`r`n" }
    }
    [System.IO.File]::WriteAllText($EnvFile, $envText, [System.Text.UTF8Encoding]::new($false))
    docker compose --env-file $EnvFile -f (Join-Path $root 'compose.demo.yml') up -d --no-deps payment-api
    if ($LASTEXITCODE -ne 0) { throw 'Could not start payment-api with Stripe test settings.' }
    Write-Host 'Stripe test checkout is ready. Leave this window open to forward signed webhooks.'
    & $stripe listen --events 'checkout.session.completed,checkout.session.async_payment_succeeded,checkout.session.async_payment_failed,checkout.session.expired' --forward-to 'http://127.0.0.1:8080/payments/webhooks/stripe' 2>&1 |
        ForEach-Object { $_.ToString() -replace 'whsec_[A-Za-z0-9]+', '[redacted webhook secret]' -replace 'sk_test_[A-Za-z0-9]+', '[redacted test key]' }
}
finally { Remove-Item Env:STRIPE_API_KEY -ErrorAction SilentlyContinue }
