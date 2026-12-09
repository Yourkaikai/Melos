# The HTML runs offline. These are browser-delivered keys, not page-dispatched key events.
param([Parameter(Mandatory)][string]$Chrome,[Parameter(Mandatory)][string]$Uri,[Parameter(Mandatory)][string]$EvidenceFolder)
$ErrorActionPreference='Stop'
function Test-Keyboard([int]$width,[int]$height){
    $profile=Join-Path $env:RUNNER_TEMP "settings-keyboard-$width"
    $portFile=Join-Path $profile 'DevToolsActivePort'
    $p=Start-Process -FilePath $Chrome -ArgumentList @('--headless=new','--no-first-run',
        '--disable-background-networking','--disable-gpu','--remote-debugging-port=0',
        "--user-data-dir=$profile","--window-size=$width,$height",$Uri) -PassThru
    $sock=$null
    try{
        $deadline=[DateTime]::UtcNow.AddSeconds(13)
        do { if(Test-Path -LiteralPath $portFile){break}; Start-Sleep -Milliseconds 150 } while([DateTime]::UtcNow -lt $deadline)
        if(!(Test-Path -LiteralPath $portFile)){throw 'Offline browser keyboard target did not open.'}
        $port=(Get-Content -LiteralPath $portFile -TotalCount 1).Trim()
        $targets=Invoke-RestMethod -Uri "http://127.0.0.1:$port/json/list" -TimeoutSec 4
        $target=$targets | Where-Object { $_.type -eq 'page' } | Select-Object -First 1
        if(!$target.webSocketDebuggerUrl){throw 'Offline browser debugging page not available.'}
        $sock=[Net.WebSockets.ClientWebSocket]::new()
        $connect=[Threading.CancellationTokenSource]::new(6000)
        try { [void]$sock.ConnectAsync([Uri]$target.webSocketDebuggerUrl,$connect.Token).GetAwaiter().GetResult() }
        finally{ $connect.Dispose() }
        $counter=@{Id=0}
        function Cdp([string]$method,[hashtable]$data=@{}){
            $counter.Id+=1
            $packet=ConvertTo-Json -InputObject @{id=$counter.Id;method=$method;params=$data} -Compress -Depth 12
            $bytes=[Text.Encoding]::UTF8.GetBytes($packet)
            $timed=[Threading.CancellationTokenSource]::new(6500)
            try{
                [void]$sock.SendAsync([ArraySegment[byte]]::new($bytes),[Net.WebSockets.WebSocketMessageType]::Text,$true,$timed.Token).GetAwaiter().GetResult()
                do {
                    $buf=[byte[]]::new(8192);$stream=[IO.MemoryStream]::new()
                    try {
                        do {
                            $part=$sock.ReceiveAsync([ArraySegment[byte]]::new($buf),$timed.Token).GetAwaiter().GetResult()
                            if($part.MessageType -eq [Net.WebSockets.WebSocketMessageType]::Close){throw 'Browser closed before the keyboard check finished.'}
                            $stream.Write($buf,0,$part.Count)
                        } while(!$part.EndOfMessage)
                        $reply=[Text.Encoding]::UTF8.GetString($stream.ToArray()) | ConvertFrom-Json
                    } finally {$stream.Dispose()}
                } while($reply.id -ne $counter.Id)
                if($reply.error){throw "Local browser test $method failed: $($reply.error.message)"}
                return $reply.result
            } finally {$timed.Dispose()}
        }
        function JS([string]$expression) {
            $out=Cdp 'Runtime.evaluate' @{expression=$expression;returnByValue=$true}
            if($out.exceptionDetails){throw "Browser evaluation failed: $($out.exceptionDetails.text)"}
            $out.result.value
        }
        function Key([string]$key,[int]$vk,[string]$code,[int]$mods=0){
            $event=@{key=$key;code=$code;windowsVirtualKeyCode=$vk;nativeVirtualKeyCode=$vk;modifiers=$mods;type='rawKeyDown'}
            Cdp 'Input.dispatchKeyEvent' $event | Out-Null
            $event.type='keyUp'
            Cdp 'Input.dispatchKeyEvent' $event | Out-Null
        }
        $checks=[Collections.Generic.List[string]]::new()
        function Assert-Browser([string]$predicate,[string]$description){
            if(!(JS $predicate)){throw "Keyboard $width x $height failed: $description"}
            $checks.Add($description)
        }
        $deadline=[DateTime]::UtcNow.AddSeconds(8)
        while(!(JS "!!document.getElementById('query') && document.readyState==='complete'")){
            if([DateTime]::UtcNow -ge $deadline){throw 'Prototype did not finish loading.'}
            Start-Sleep -Milliseconds 120
        }
        Cdp 'Emulation.setDeviceMetricsOverride' @{width=$width;height=$height;deviceScaleFactor=1;mobile=$false;screenWidth=$width;screenHeight=$height} | Out-Null
        $actual=JS 'JSON.stringify([innerWidth,innerHeight])'
        Assert-Browser "innerWidth===$width && innerHeight===$height" "requested CSS viewport, observed $actual"
        $mockWidth=[Math]::Min($width,840)
        $mockHeight=if($width -le 810 -or $height -le 585){496}else{640}
        Assert-Browser "Math.round(document.getElementById('mock-window').getBoundingClientRect().width)===$mockWidth && Math.round(document.getElementById('mock-window').getBoundingClientRect().height)===$mockHeight" "actual reviewed Melos window $mockWidth x $mockHeight"
        Assert-Browser "document.getElementById('capsule-hero').naturalWidth===578 && document.getElementById('capsule-hero').naturalHeight===112 && Math.round(document.getElementById('capsule-hero').getBoundingClientRect().height)===112 && getComputedStyle(document.getElementById('capsule-hero')).objectFit==='cover'" 'original hero 578 x 112 remains 112 high; narrow only crops sides'
        Assert-Browser "getComputedStyle(document.getElementById('navigation')).backgroundImage.startsWith('url(') && document.getElementById('navigation').dataset.active==='display' && document.getElementById('navigation').childElementCount===8" 'untouched native rail art and eight labels'

        # Record only trusted keys delivered through Chrome's input domain.
        JS "window.keyAudit=[];document.addEventListener('keydown',e=>{if(e.isTrusted)window.keyAudit.push(e.key)},true);true" | Out-Null
        Key 'f' 70 'KeyF' 2
        Assert-Browser "document.activeElement.id==='query'" 'Ctrl+F brought focus to search'
        Cdp 'Input.insertText' @{text='胶囊位置'} | Out-Null
        Assert-Browser "document.getElementById('hit-0').textContent.includes('任务栏位置')" '"胶囊位置" result'
        Key 'Tab' 9 'Tab'
        Assert-Browser "document.activeElement.id==='hit-0'" 'Tab reached search result'
        Key 'Escape' 27 'Escape'
        Assert-Browser "document.activeElement.id==='query' && query.value==='胶囊位置' && searchpanel.hidden && !query.hasAttribute('aria-activedescendant')" 'Esc from result returned to query without clearing it'
        Key 'a' 65 'KeyA' 2
        Cdp 'Input.insertText' @{text='字号'} | Out-Null
        Assert-Browser "document.querySelectorAll('#resultlist [role=option]').length===1" 'only one real font setting'
        Key 'Enter' 13 'Enter'
        Assert-Browser "document.activeElement.id==='font-size-value' && document.activeElement.value==='125'" 'Enter reached the preview range input'
        Key 'ArrowLeft' 37 'ArrowLeft'
        Assert-Browser "document.activeElement.value==='120' && document.getElementById('font-value-readout').value==='120%'" 'Left arrow changed value by 5 percentage points'
        Key 'f' 70 'KeyF' 2
        Cdp 'Input.insertText' @{text='xyz-melos-no-result'} | Out-Null
        Assert-Browser "!document.getElementById('empty').hidden && !query.hasAttribute('aria-activedescendant') && document.getElementById('live').textContent.includes('没有找到')" 'no match has no stale result; polite status has content'
        Key 'Tab' 9 'Tab'
        Assert-Browser "document.activeElement.id==='clear'" 'Tab reached clear search'
        Key 'Escape' 27 'Escape'
        Assert-Browser "document.activeElement.id==='query' && query.value==='xyz-melos-no-result' && searchpanel.hidden && !document.getElementById('page-appearance').hidden && keyAudit.filter(x=>x==='Tab').length===2 && keyAudit.filter(x=>x==='Escape').length===2" 'Esc from clear returned to the retained query, without leaving Appearance'
        $log="Trusted Chrome keyboard checks at $width x $height ($($checks.Count) passed): $($checks -join '; ')"
        Write-Host $log
        Add-Content -LiteralPath (Join-Path $EvidenceFolder 'prototype-verification.txt') -Value $log -Encoding utf8
    } finally {
        if($sock){$sock.Dispose()}
        if($p -and !$p.HasExited){Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue}
    }
}
Test-Keyboard 930 768
Test-Keyboard 720 640
Test-Keyboard 840 550
