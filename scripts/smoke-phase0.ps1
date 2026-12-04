param([string]$BaseUrl = 'http://127.0.0.1:8080')

$ErrorActionPreference = 'Stop'
$BaseUrl = $BaseUrl.TrimEnd('/')

function Assert-Status([string]$Method, [string]$Path, [int]$Expected, [string]$Body = '') {
    $arguments = @{ Uri = "$BaseUrl$Path"; Method = $Method; UseBasicParsing = $true; ErrorAction = 'Stop' }
    if ($Body) { $arguments.Body = $Body; $arguments.ContentType = 'application/json' }
    try { $status = [int](Invoke-WebRequest @arguments).StatusCode }
    catch {
        if ($null -eq $_.Exception.Response) { throw }
        $status = [int]$_.Exception.Response.StatusCode
    }
    if ($status -ne $Expected) { throw "$Method $Path returned $status; expected $Expected" }
    Write-Output "$Method $Path -> $status"
}

Assert-Status GET '/' 200
Assert-Status POST '/auth/login' 401 '{"email":"nobody@example.test","password":"not-a-valid-password"}'
Assert-Status GET '/auth/me' 401
Assert-Status GET '/api/locations' 401
Assert-Status GET '/api/unknown' 404
Assert-Status GET '/internal/events' 404
Assert-Status GET '/metrics' 404
Assert-Status GET '/payments' 404

Write-Output 'Phase 0 HTTP ingress smoke checks passed.'
