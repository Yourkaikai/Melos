function ResolvePublicBrowser([string]$engine) {
    $relative=if($engine -eq 'Chrome'){'Google\Chrome\Application\chrome.exe'}else{'Mozilla Firefox\firefox.exe'}
    $pattern=if($engine -eq 'Chrome'){'(?i)Google'}else{'(?i)Mozilla'}
    $candidates=@((Join-Path $env:ProgramFiles $relative),(Join-Path $env:LOCALAPPDATA ('Programs\'+$relative)))
    $p86=[Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    if($p86){$candidates+=(Join-Path $p86 $relative)}
    $path=@($candidates|Where-Object {Test-Path -LiteralPath $_ -PathType Leaf})|Select-Object -First 1
    if(!$path){throw "No preinstalled genuine $engine in the hosted guest"}
    return @{path=$path;version=(Get-Item -LiteralPath $path).VersionInfo.ProductVersion;publisher=(FileSignature $path $pattern)}
}
function OpenPublicBrowser([string]$engine,[string]$exe,[string]$profile,[string]$url) {
    if($engine -eq 'Chrome'){
        $argsList=@('--no-first-run','--no-default-browser-check','--disable-sync','--remote-debugging-address=127.0.0.1',
           '--remote-debugging-port=0',"--user-data-dir=$(Quote $profile)",(Quote $url)) -join ' '
        $null=StartOwned $exe $argsList (Split-Path -Parent $exe)
        return $null
    }
    if(!$env:GECKOWEBDRIVER){throw 'The hosted Firefox runner did not expose its preinstalled GeckoDriver'}
    $driver=Join-Path $env:GECKOWEBDRIVER 'geckodriver.exe'
    if(!(Test-Path -LiteralPath $driver -PathType Leaf)){throw 'Hosted-image GeckoDriver not found; no external driver downloaded'}
    $driverVersion=(& $driver --version|Select-Object -First 1)
    if($LASTEXITCODE -or $driverVersion -notmatch '^geckodriver 0\.\d+\.\d+'){throw 'Could not identify the hosted-image GeckoDriver'}
    Note 'HOSTED_DRIVER' @{version=$driverVersion;sha256=(Get-FileHash -LiteralPath $driver -Algorithm SHA256).Hash}
    $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    $listener.Start();$port=([Net.IPEndPoint]$listener.LocalEndpoint).Port;$listener.Stop()
    $addr="http://127.0.0.1:$port"
    $null=StartOwned $driver "--host 127.0.0.1 --port $port --log fatal" (Split-Path -Parent $driver)
    $online=$false
    for($i=0;$i -lt 20;$i++){
        try{$resp=Invoke-RestMethod -Uri ($addr+'/status') -TimeoutSec 2;$online=[bool]$resp.value.ready;if($online){break}}catch{}
        Start-Sleep -Milliseconds 220
    }
    if(!$online){throw 'Documented runner-installed Firefox driver did not start on IPv4 loopback'}
    $caps=@{capabilities=@{alwaysMatch=@{browserName='firefox';acceptInsecureCerts=$false;
        'moz:firefoxOptions'=@{binary=$exe;args=@('-profile',$profile)}}}}
    $resp=Invoke-RestMethod -Uri ($addr+'/session') -Method Post -ContentType 'application/json' -Body ($caps|ConvertTo-Json -Depth 7) -TimeoutSec 25
    $session=$resp.value.sessionId
    if($session -notmatch '^[a-f0-9-]{36}$'){throw 'No verified local Firefox WebDriver session'}
    $script:driverSessionRoot=$addr+'/session/'+$session
    @{port=$port;session=$session}|ConvertTo-Json -Compress|Set-Content -LiteralPath (Join-Path $profile 'firefox-observer.json')
    $null=Invoke-RestMethod -Uri ($script:driverSessionRoot+'/url') -Method Post -ContentType 'application/json' -Body (@{url=$url}|ConvertTo-Json) -TimeoutSec 35
    return $driverVersion
}
