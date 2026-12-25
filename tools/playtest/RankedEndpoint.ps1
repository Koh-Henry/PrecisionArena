# DevTools validates the JSON with the game parser. Also check the operator's exact selection.
function Assert-RankedEndpoint(
    [object]$Endpoint,
    [string]$ServerHost,
    [int]$ServerPort,
    [string]$ServerPin,
    [string]$BuildId,
    [switch]$Hosted
) {
    if ($Endpoint.host -cne $ServerHost -or $Endpoint.port -ne $ServerPort -or
        $Endpoint.pin -cne $ServerPin -or $Endpoint.buildId -cne $BuildId) {
        throw 'Packaged ranked endpoint or build ID differs from the request.'
    }
    if (-not $Hosted) { return }

    # Do not resolve DNS during packaging. The rehearsal uses a reserved .test name.
    $address = $null
    if ($ServerHost -match '(^|\.)localhost\.?$' -or $ServerHost -in '*', '+' -or
        ([Net.IPAddress]::TryParse($ServerHost, [ref]$address) -and
            ([Net.IPAddress]::IsLoopback($address) -or $address -eq [Net.IPAddress]::Any -or $address -eq [Net.IPAddress]::IPv6Any))) {
        throw 'Hosted Ranked cannot use localhost, a loopback IP or a wildcard address.'
    }
}
