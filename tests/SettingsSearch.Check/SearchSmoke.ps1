param([Parameter(Mandatory)][string]$Application)
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_OS -ne 'Windows' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted') {
    throw 'Use this smoke test only on an isolated Windows CI desktop.'
}
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Windows.Forms

function Wait-For($Description, [scriptblock]$Condition) {
    $until = [DateTime]::UtcNow.AddSeconds(15)
    do {
        $result = & $Condition
        if ($result) { return $result }
        Start-Sleep -Milliseconds 100
    } while ([DateTime]::UtcNow -lt $until)
    throw "Did not observe: $Description"
}
function By-Id($Root, [string]$Id) {
    if ($null -eq $Root) { return $null }
    $cond = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Id)
    return $Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $cond)
}
$env:AFMEDIABAR_DATA_DIR = Join-Path $env:RUNNER_TEMP ('melos-settings-search-' + [Guid]::NewGuid().ToString('N'))
$env:AFMEDIABAR_UPDATE_MANIFEST_URL = Join-Path $env:AFMEDIABAR_DATA_DIR 'missing-manifest.json'
$null = New-Item -ItemType Directory -Path $env:AFMEDIABAR_DATA_DIR -Force
[IO.File]::WriteAllText((Join-Path $env:AFMEDIABAR_DATA_DIR 'settings.json'),
    '{"schemaVersion":2,"settings":{"lyricsEnabled":false,"launchAtStartup":false,"interfaceLanguage":"English","update":{"autoCheckEnabled":false,"lastSeenVersion":"1.4.2"}}}')
$exe = (Resolve-Path $Application).Path
$shell = New-Object -ComObject WScript.Shell
$proc = Start-Process -FilePath $exe -ArgumentList '--startup' -WorkingDirectory (Split-Path $exe) -PassThru
try {
    # The second (manual) launch exercises the real open-settings entry point of the normal application.
    Start-Sleep -Milliseconds 1750
    $open = Start-Process -FilePath $exe -WorkingDirectory (Split-Path $exe) -PassThru
    if (!$open.WaitForExit(20000) -or $open.ExitCode -ne 0) { throw 'Manual activation did not hand off to the running instance' }
    $processCondition = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $proc.Id)
    $window = Wait-For 'settings window after normal manual activation' {
        foreach ($candidate in [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $processCondition)) {
            if (By-Id $candidate 'SearchInput') { return $candidate }
        }
    }
    $inputBox = By-Id $window 'SearchInput'
    $pattern = $inputBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
    $null = Wait-For 'initial Taskbar section in the default Display Modes landing page' { By-Id $window 'AutomaticWidthOption' }
    Write-Host 'PASS default landing: Taskbar section is exposed by the normal settings window.'

    function Pick-By-Keyboard([string]$Query) {
        $null = $shell.AppActivate($proc.Id)
        [System.Windows.Forms.SendKeys]::SendWait('^f')
        $null = Wait-For 'Ctrl+F focuses the settings search box' { $inputBox.Current.HasKeyboardFocus }
        $pattern.SetValue($Query)
        Start-Sleep -Milliseconds 200
        if ($pattern.Current.Value -ne $Query) { throw "Search input lost value: $Query" }
        [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
        $null = Wait-For "Enter selected an actual search hit for '$Query'" { $pattern.Current.Value -eq '' }
        # The production search queues navigation/reveal on the dispatcher after clearing the box.
        Start-Sleep -Milliseconds 600
        Write-Host "PASS Ctrl+F and Enter accepted: $Query"
    }

    Pick-By-Keyboard 'Floating Desktop Card'
    $null = Wait-For 'Desktop Card section after selecting its search hit' { By-Id $window 'DesktopCardOpenToggle' }
    function Other-ModesExpander {
        $byName = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty, 'Other display modes')
        $patternId = [System.Windows.Automation.ExpandCollapsePattern]::Pattern
        foreach ($candidate in $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $byName)) {
            $expander = $null
            if ($candidate.TryGetCurrentPattern($patternId, [ref]$expander)) { return $expander }
        }
    }
    $shortChinese = -join @(0x5176,0x4ed6,0x6a21,0x5f0f | ForEach-Object { [char]$_ })
    foreach ($query in @('other modes', $shortChinese)) {
        # Clear any prior expansion before each query; merely keeping the old card visible is not a pass.
        $expander = Wait-For 'matching Other display modes foldout' { Other-ModesExpander }
        if ($expander.Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Expanded) {
            $expander.Collapse()
        }
        $null = Wait-For 'Other display modes actually starts collapsed' {
            (Other-ModesExpander).Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Collapsed
        }
        Pick-By-Keyboard $query
        $null = Wait-For "search expanded the named Other display modes foldout for '$query'" {
            (Other-ModesExpander).Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Expanded
        }
        $null = Wait-For "Desktop Card still exposed after '$query'" { By-Id $window 'DesktopCardOpenToggle' }
        if (By-Id $window 'AutomaticWidthOption') { throw "Search switched the display context back to Taskbar: $query" }
        Write-Host "PASS Desktop Card context retained: $query"
    }
} finally {
    if ($open -and !$open.HasExited) { $open.Kill(); $open.WaitForExit() }
    $proc.Refresh()
    if (!$proc.HasExited) { $proc.Kill(); $proc.WaitForExit() }
}
