function Assert-HostedAddress([string]$ServerHost) {
    # Do not resolve DNS during packaging. The rehearsal uses a reserved .test name.
    $address = $null
    if ($ServerHost -match '(^|\.)localhost\.?$' -or $ServerHost -in '*', '+' -or
        ([Net.IPAddress]::TryParse($ServerHost, [ref]$address) -and
            ([Net.IPAddress]::IsLoopback($address) -or $address -eq [Net.IPAddress]::Any -or $address -eq [Net.IPAddress]::IPv6Any))) {
        throw 'Hosted Ranked cannot use localhost, a loopback IP or a wildcard address.'
    }
}
