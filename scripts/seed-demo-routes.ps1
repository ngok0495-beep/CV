param([string]$ProjectName = 'cv')

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$credentialsPath = Join-Path $PSScriptRoot '.demo-credentials.json'
$envPath = Join-Path $root '.env.demo'
if (-not (Test-Path -LiteralPath $credentialsPath)) { throw "Synthetic admin credentials missing: $credentialsPath" }
if (-not (Test-Path -LiteralPath $envPath)) { throw "Demo environment missing: $envPath" }
$credentials = Get-Content -LiteralPath $credentialsPath -Raw | ConvertFrom-Json
if (-not $credentials.admin_email -or -not $credentials.admin_password) { throw 'Synthetic admin credentials are incomplete' }
$keyLine = Get-Content -LiteralPath $envPath | Where-Object { $_ -match '^INTERNAL_API_KEY=' } | Select-Object -First 1
if (-not $keyLine) { throw 'INTERNAL_API_KEY missing from demo environment' }
$env:ADMIN_SEED_EMAIL = $credentials.admin_email
$env:ADMIN_SEED_PASSWORD = $credentials.admin_password
$env:INTERNAL_API_KEY = ($keyLine -split '=', 2)[1].Trim('"')
$seedPath = Join-Path $PSScriptRoot 'seed-demo-routes.mjs'
docker run --rm --network "${ProjectName}_backend" --env ADMIN_SEED_EMAIL --env ADMIN_SEED_PASSWORD --env INTERNAL_API_KEY `
  --mount "type=bind,source=$seedPath,target=/seed.mjs,readonly" node:22-alpine node /seed.mjs
if ($LASTEXITCODE -ne 0) { throw "Synthetic route seed failed with exit code $LASTEXITCODE" }
