param(
    [string]$ApiKey = $env:INTERNAL_API_KEY,
    [string]$DemoEmail = 'demo.user@example.test',
    [string]$DemoPassword = $env:DEMO_USER_PASSWORD
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($ApiKey)) { throw 'Provide -ApiKey or set INTERNAL_API_KEY.' }
$headers = @{ 'x-api-key' = $ApiKey }

function Invoke-Service([int]$port, [string]$method, [string]$path, [object]$body = $null) {
    $parameters = @{ Uri = "http://localhost:$port$path"; Method = $method; Headers = $headers; ErrorAction = 'Stop' }
    if ($null -ne $body) {
        $parameters.ContentType = 'application/json'
        $parameters.Body = ConvertTo-Json -InputObject $body -Depth 8 -Compress
    }
    return Invoke-RestMethod @parameters
}

function Wait-Reference([int]$port, [string]$source, [string]$resource, [object]$id) {
    for ($attempt = 0; $attempt -lt 30; $attempt++) {
        try { return Invoke-Service $port 'Get' "/internal/refs/$source/$resource/$id" }
        catch {
            if ([int]$_.Exception.Response.StatusCode -ne 404) { throw }
            Start-Sleep -Seconds 2
        }
    }
    throw "Timed out waiting for $source/$resource/$id at port $port."
}

function Find-Or-Create([int]$port, [string]$resource, [string]$field, [string]$value, [hashtable]$body) {
    $items = @(Invoke-Service $port 'Get' "/${resource}?limit=100")
    $existing = $items | Where-Object { $_.$field -eq $value } | Select-Object -First 1
    if ($existing) { return $existing }
    return Invoke-Service $port 'Post' "/$resource" $body
}

$operator = Find-Or-Create 3002 'operators' 'name' 'Demo Express' @{ name = 'Demo Express'; phone = '0900000000' }
$origin = Find-Or-Create 3002 'stations' 'name' 'Demo Hà Nội' @{ name = 'Demo Hà Nội'; city = 'Hà Nội'; address = 'Bến xe mẫu Hà Nội' }
$destination = Find-Or-Create 3002 'stations' 'name' 'Demo Hải Phòng' @{ name = 'Demo Hải Phòng'; city = 'Hải Phòng'; address = 'Bến xe mẫu Hải Phòng' }
$routes = @(Invoke-Service 3002 'Get' '/routes?limit=100')
$route = $routes | Where-Object { $_.origin_station_id -eq "$($origin.id)" -and $_.destination_station_id -eq "$($destination.id)" } | Select-Object -First 1
if (-not $route) {
    $route = Invoke-Service 3002 'Post' '/routes' @{ origin_station_id = $origin.id; destination_station_id = $destination.id; distance_km = 120; duration_min = 150 }
}
$bus = Find-Or-Create 3002 'buses' 'plate_number' 'DEMO-001' @{ operator_id = $operator.id; plate_number = 'DEMO-001'; bus_type = 'SEATED'; total_seats = 2 }
$seats = @(Invoke-Service 3002 'Get' '/seat_templates?limit=100')
foreach ($seatCode in @('A01', 'A02')) {
    if (-not ($seats | Where-Object { $_.bus_id -eq "$($bus.id)" -and $_.seat_code -eq $seatCode })) {
        $column = if ($seatCode -eq 'A01') { 1 } else { 2 }
        Invoke-Service 3002 'Post' '/seat_templates' @{ bus_id = $bus.id; seat_code = $seatCode; floor = 1; row_no = 1; col_no = $column } | Out-Null
    }
}

Wait-Reference 3003 'catalog' 'routes' $route.id | Out-Null
Wait-Reference 3003 'catalog' 'buses' $bus.id | Out-Null
$departure = [DateTime]::UtcNow.Date.AddDays(7).AddHours(8)
$arrival = $departure.AddMinutes(150)
$trip = Invoke-Service 3003 'Post' '/trips' @{ route_id = $route.id; bus_id = $bus.id; departure_time = $departure.ToString('o'); arrival_time = $arrival.ToString('o'); base_price = 250000 }
Invoke-Service 3003 'Post' '/trip_seats' @{ trip_id = $trip.id; seat_code = 'A01'; price = 250000 } | Out-Null
Invoke-Service 3003 'Post' '/trip_seats' @{ trip_id = $trip.id; seat_code = 'A02'; price = 250000 } | Out-Null

$credentialsPath = Join-Path $PSScriptRoot '.demo-credentials.json'
if ([string]::IsNullOrWhiteSpace($DemoPassword)) {
    if (Test-Path -LiteralPath $credentialsPath) {
        $saved = Get-Content -LiteralPath $credentialsPath -Raw | ConvertFrom-Json
        if ($saved.email -eq $DemoEmail) { $DemoPassword = $saved.password }
    }
    if ([string]::IsNullOrWhiteSpace($DemoPassword)) {
        $random = New-Object byte[] 24
        $generator = [Security.Cryptography.RandomNumberGenerator]::Create()
        try { $generator.GetBytes($random) } finally { $generator.Dispose() }
        $DemoPassword = [Convert]::ToBase64String($random)
        @{ email = $DemoEmail; password = $DemoPassword } | ConvertTo-Json | Set-Content -LiteralPath $credentialsPath -Encoding UTF8
    }
}
$registered = Invoke-Service 3001 'Post' '/auth/register' @{ email = $DemoEmail; password = $DemoPassword; full_name = 'Khách mẫu'; phone = '0900000001' }
$userId = $registered.id
$profileReady = $false
for ($attempt = 0; $attempt -lt 30; $attempt++) {
    try { Invoke-Service 3007 'Get' "/users/$userId" | Out-Null; $profileReady = $true; break }
    catch {
        if ([int]$_.Exception.Response.StatusCode -ne 404) { throw }
        Start-Sleep -Seconds 2
    }
}
if (-not $profileReady) { throw "Timed out waiting for user profile $userId." }
Wait-Reference 3004 'user' 'user_profiles' $userId | Out-Null
Wait-Reference 3004 'trip' 'trips' $trip.id | Out-Null
$booking = Invoke-Service 3004 'Post' '/bookings' @{ user_id = $userId; trip_id = $trip.id; total_amount = 250000; hold_expires_at = [DateTime]::UtcNow.AddMinutes(30).ToString('o') }
Invoke-Service 3004 'Post' '/booking_items' @{ booking_id = $booking.id; seat_code = 'A01'; price = 250000; passenger_name = 'Khách mẫu'; passenger_phone = '0900000001' } | Out-Null
Wait-Reference 3005 'booking' 'bookings' $booking.id | Out-Null
$payment = Invoke-Service 3005 'Post' '/payments' @{ booking_id = $booking.id; amount = 250000; method = 'DEMO' }
Wait-Reference 3004 'payment' 'payments' $payment.id | Out-Null
Wait-Reference 3006 'payment' 'payments' $payment.id | Out-Null

Write-Output "Demo data ready: user=$userId trip=$($trip.id) booking=$($booking.id) payment=$($payment.id)"
if (Test-Path -LiteralPath $credentialsPath) { Write-Output "Demo account credentials: $credentialsPath" }
