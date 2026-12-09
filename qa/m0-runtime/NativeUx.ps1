# Original native WPF surfaces only; no reflection, injection or fabricated UI.
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
function ById($win,[string]$id){ FindUia $win ([Windows.Automation.AutomationElement]::AutomationIdProperty) $id }
function ByName($win,[string]$name){ FindUia $win ([Windows.Automation.AutomationElement]::NameProperty) $name }
function Hwnd($win){ [IntPtr]$win.Current.NativeWindowHandle }
function VisibleOwned($p) {
    foreach($w in @(OwnWindows $p.Id)){
        try{if(!$w.Current.IsOffscreen -and [MelosOwnedMouse]::Owns((Hwnd $w),$p.Id)){$w}}
        catch [Windows.Automation.ElementNotAvailableException]{}
    }
}
function WaitResult([string]$purpose,[scriptblock]$observation,[int]$seconds=12){
    $end=[DateTime]::UtcNow.AddSeconds($seconds)
    do{
        try{$polledValue=& $observation;if($polledValue){return $polledValue}}catch [Windows.Automation.ElementNotAvailableException]{}
        Start-Sleep -Milliseconds 180
    }while([DateTime]::UtcNow -lt $end)
    throw "Did not observe $purpose in the original visible candidate UI."
}
function NativeKeys($win,[int]$owner,[string]$keys){
    $h=Hwnd $win
    if(![MelosOwnedMouse]::Owns($h,$owner)){throw 'Refuse keys without exact owned window.'}
    $null=[MelosOwnedMouse]::SetForegroundWindow($h)
    Start-Sleep -Milliseconds 100
    if([MelosOwnedMouse]::GetForegroundWindow() -ne $h){throw 'Expected window not foreground; no keys sent.'}
    [Windows.Forms.SendKeys]::SendWait($keys)
}
function CurrentFocus([int]$owner){
    $e=[Windows.Automation.AutomationElement]::FocusedElement
    if($e -and $e.Current.ProcessId -eq $owner){return @{id=$e.Current.AutomationId;name=$e.Current.Name;class=$e.Current.ClassName}}
    return @{id='';name='';class=''}
}
function Shot($win,[int]$owner,[string]$name){
    try{
        if($name -cnotmatch '^[a-z0-9-]+$'){return}
        $h=Hwnd $win
        $null=[MelosOwnedMouse]::SetForegroundWindow($h)
        Start-Sleep -Milliseconds 240
        $r=$win.Current.BoundingRectangle;$b=[Windows.Forms.Screen]::FromHandle($h).Bounds
        $x=[Math]::Max([int]$r.Left,$b.Left);$y=[Math]::Max([int]$r.Top,$b.Top)
        $w=[Math]::Min([int]$r.Right,$b.Right)-$x;$hh=[Math]::Min([int]$r.Bottom,$b.Bottom)-$y
        if(![MelosOwnedMouse]::Owns($h,$owner) -or [MelosOwnedMouse]::GetForegroundWindow() -ne $h -or
           ![MelosOwnedMouse]::HitOwner(($x+[int]($w/2)),($y+[int]($hh/2)),$owner) -or $w -lt 120 -or $hh -lt 88){return}
        $bmp=[Drawing.Bitmap]::new($w,$hh)
        try{
            $g=[Drawing.Graphics]::FromImage($bmp)
            try{$g.CopyFromScreen($x,$y,0,0,$bmp.Size)}finally{$g.Dispose()}
            $unique=[Collections.Generic.HashSet[int]]::new()
            for($j=8;$j -lt $hh;$j+=13){for($i=8;$i -lt $w;$i+=13){$null=$unique.Add($bmp.GetPixel($i,$j).ToArgb())}}
            if($unique.Count -lt 12){Say "SCREEN_UNVERIFIED $name near-empty raster";return}
            $bmp.Save((Join-Path $Evidence ($name+'.png')),[Drawing.Imaging.ImageFormat]::Png)
            Say "SCREEN_ACTUAL $name $($w)x$hh pixelValues=$($unique.Count)"
        }finally{$bmp.Dispose()}
    }catch{Say "SCREEN_UNVERIFIED $name ($($_.Exception.GetType().Name))"}
}
function ClickElement($el,[int]$owner){
    if(!$el -or $el.Current.IsOffscreen -or !$el.Current.IsEnabled -or $el.Current.ProcessId -ne $owner){throw 'Expected visible owned enabled control.'}
    $r=$el.Current.BoundingRectangle
    if(!$r.IsEmpty -and $r.Width -ge 4 -and $r.Height -ge 4 -and
       [MelosOwnedMouse]::Click([int]($r.Left+$r.Width/2),[int]($r.Top+$r.Height/2),$owner)){return 'guarded OS pointer'}
    $inv=$null
    if($el.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$inv)){$inv.Invoke();return 'original visible UIA Invoke'}
    if($el.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern,[ref]$inv)){$inv.Toggle();return 'original visible UIA Toggle'}
    throw 'No pointer or standard UIA action for this original element.'
}
function TryActions($window,[string[]]$ids,[string[]]$names){
    foreach($key in $ids){$x=ById $window $key;if($x -and !$x.Current.IsOffscreen -and $x.Current.IsEnabled){return $x}}
    foreach($key in $names){$x=ByName $window $key;if($x -and !$x.Current.IsOffscreen -and $x.Current.IsEnabled){return $x}}
    return $null
}
function RunSettings($p,[string]$exe,[string]$conf){
    $win=$null
    try{
        $old=$env:AFMEDIABAR_DATA_DIR
        try{$env:AFMEDIABAR_DATA_DIR=$conf;$child=StartOwned $exe}finally{$env:AFMEDIABAR_DATA_DIR=$old}
        if(!$child.WaitForExit(16000) -or $child.ExitCode -ne 0 -or $p.HasExited){throw 'Ordinary second launch did not activate same process.'}
        $win=WaitResult 'Settings original window and visible SearchInput' {
            foreach($w in @(VisibleOwned $p)){ $box=ById $w 'SearchInput';if($box -and !$box.Current.IsOffscreen){return $w} }
        } 23
        Shot $win $p.Id 'settings-original-window'
        $searchElement=ById $win 'SearchInput'
        NativeKeys $win $p.Id '^f'
        $f=WaitResult 'Ctrl+F keyboard focus on SearchInput' {$test=CurrentFocus $p.Id;if($test.id -ceq 'SearchInput'){return $test}} 4
        NativeKeys $win $p.Id 'lyrics'
        $searchValuePattern=$searchElement.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
        $null=WaitResult 'typed lyrics query' {if($searchValuePattern.Current.Value -ceq 'lyrics'){return 'typed'}} 4
        $during=CurrentFocus $p.Id
        if($during.id -cne 'SearchInput'){throw 'Typing lost focus before committing a suggestion.'}
        NativeKeys $win $p.Id '{ESC}'
        Start-Sleep -Milliseconds 300
        $esc=CurrentFocus $p.Id
        if($esc.id -ceq 'SearchInput'){throw 'Escape did not leave settings search.'}
        NativeKeys $win $p.Id '^f'
        NativeKeys $win $p.Id 'show lyrics'
        $q=WaitResult 'second keyboard query' {if($searchValuePattern.Current.Value -ceq 'show lyrics'){return $searchValuePattern.Current.Value}} 4
        NativeKeys $win $p.Id '{ENTER}'
        $toggle=WaitResult 'Lyrics page content, not sidebar, after Enter' {
            $x=TryActions $win @('ShowLyricsToggle') @('Show lyrics');if($x){return $x}
        } 10
        $after=CurrentFocus $p.Id
        Say ("SETTINGS_ROUTE Ctrl+F focus="+$f.id+" typed=lyrics Escape focus="+$esc.id+" committed="+$q+" revealed="+$toggle.Current.Name+" actual committed focus="+$after.id)
        Shot $win $p.Id 'settings-lyrics-keyboard-route'
        $settings=Join-Path $conf 'settings.json'
        if((Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json).settings.lyricsEnabled -ne $false){throw 'Fixture expected original global lyrics OFF.'}
        $act=ClickElement $toggle $p.Id
        $null=WaitResult 'persisted ON after original global Show lyrics button' {
            if((Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json).settings.lyricsEnabled -eq $true){return 'on'}
        } 8
        Say "LYRICS_GLOBAL_TOGGLE original activation ($act), persisted on"
        return @{focusAfterTyping=$during.id;escapeFocus=$esc.id;destination=$toggle.Current.Name;focusAfterCommit=$after.id;
            persistedLyrics=$true;activation=$act;limit='routing does not establish Narrator announcement'}
    }finally{if($win){try{NativeKeys $win $p.Id '%{F4}'}catch{}}}
}
function RunCardLyrics($p,[string]$song){
    $card=FindCard $p.Id $song
    $null=[MelosOwnedMouse]::SetForegroundWindow((Hwnd $card))
    $ids=@('LyricsToggleButton','WideLyricsToggleButton','LyricsButton','WideLyricsButton','SquareLyricsButton','BarLyricsButton','ToggleLyricsButton','PopLyricsButton')
    $li=TryActions $card $ids @('Show synced lyrics')
    if(!$li){throw 'No verified original card lyrics control available.'}
    $before=[string]$li.Current.Name
    $act=ClickElement $li $p.Id
    $opened=WaitResult 'card lyrics action changes to Hide synced lyrics' {
        $x=TryActions $card @() @('Hide synced lyrics')
        if($x){return $x}
        if($li.Current.Name -cne $before -and $li.Current.Name -match '(?i)hide.+lyric'){return $li}
    } 8
    Shot $card $p.Id 'card-original-lyrics-on'
    $act2=ClickElement $opened $p.Id
    $closed=WaitResult 'card lyrics action restores its original show control' {
        $x=TryActions $card @() @('Show synced lyrics')
        if($x){return $x}
        if($li.Current.Name -ceq $before){return $li}
    } 8
    return @{openAction=$act;closeAction=$act2;after=$closed.Current.Name;limit='offline no real lyric retrieval or synchronization tested'}
}
function RunFocus($p,[string]$song){
    $card=FindCard $p.Id $song;$cardHandle=Hwnd $card
    $null=[MelosOwnedMouse]::SetForegroundWindow($cardHandle)
    $entered=$null
    $before=@(VisibleOwned $p|ForEach-Object{(Hwnd $_).ToInt64()})
    $ids=@('FocusModeButton','FocusButton','FocusLaunchButton','WideFocusButton','SquareFocusButton','BarFocusButton','CoverFocusButton')
    $moreIds=@('StyleButton','WideStyleButton','SquareStyleButton','BarStyleButton','MoreButton','WideMoreButton','SquareMoreButton','BarMoreButton')
    $choice=TryActions $card $ids @('Focus mode','Focus Mode','Open Focus mode')
    $route='direct-card'
    if(!$choice){
        $route='original-card-more'
        $more=TryActions $card $moreIds @('More','More options','Switch card style')
        if(!$more){throw 'No verified original direct or overflow Focus action.'}
        $null=ClickElement $more $p.Id
        $choice=WaitResult 'original popup Focus action' {
            $windows=@($card)+@(VisibleOwned $p)
            foreach($w in $windows){$x=TryActions $w @('PopFocusLaunchButton','FocusMenuItem') @('Focus mode','Focus Mode','Open Focus mode');if($x){return $x}}
        } 5
    }
    try{
        $method=ClickElement $choice $p.Id
        Start-Sleep -Seconds 5
        $all=@(VisibleOwned $p|Where-Object{(Hwnd $_).ToInt64() -notin $before})
        foreach($w in $all){
            $r=$w.Current.BoundingRectangle;$bounds=[Windows.Forms.Screen]::FromHandle((Hwnd $w)).Bounds
            Say ('FOCUS_WINDOW_OBSERVED '+(@{name=$w.Current.Name;class=$w.Current.ClassName;automationId=$w.Current.AutomationId;
                width=$r.Width;height=$r.Height;screenWidth=$bounds.Width;screenHeight=$bounds.Height}|ConvertTo-Json -Compress))
            if($r.Width -ge $bounds.Width*.9 -and $r.Height -ge $bounds.Height*.85){
                $handle=Hwnd $w
                Start-Sleep -Milliseconds 1350
                if(@(VisibleOwned $p|Where-Object{(Hwnd $_) -eq $handle}).Count -eq 1){$entered=$w;break}
            }
        }
        if(!$entered){throw 'Action did not reach a persistent separate screen-size window; a transient or display picker is not a Focus pass.'}
        Shot $entered $p.Id 'focus-original-window'
        $h=Hwnd $entered;$rec=$entered.Current.BoundingRectangle
        NativeKeys $entered $p.Id '{ESC}'
        Start-Sleep -Milliseconds 650
        $exit='Escape'
        if(@(VisibleOwned $p|Where-Object{(Hwnd $_) -eq $h}).Count){$exit='Alt+F4 after Escape left it visible';NativeKeys $entered $p.Id '%{F4}'}
        $null=WaitResult 'Focus closed while same original card survives' {
            $now=@(VisibleOwned $p|ForEach-Object{Hwnd $_})
            if($h -notin $now -and $cardHandle -in $now){return 'closed'}
        } 9
        $entered=$null
        return @{route=$route;openInput=$method;closeInput=$exit;width=$rec.Width;height=$rec.Height;originalCardSurvived=$true;
            limit='persistent WPF surface only, not timed lyrics, physical GPU, readiness of WebView2 or renderer quality'}
    }finally{if($entered){try{NativeKeys $entered $p.Id '%{F4}'}catch{}}}
}
