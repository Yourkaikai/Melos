param([Parameter(Mandatory=$true)][string]$Evidence)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
if ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:GITHUB_ACTIONS -ne 'true' -or
    $env:GITHUB_REF -cne 'refs/heads/qa/real-playback-endpoint-20261209' -or
    ![Environment]::UserInteractive -or (Get-Process -Id $PID).SessionId -eq 0) {throw 'Interactive disposable GitHub Windows only'}
$root=[IO.Path]::GetFullPath($env:RUNNER_TEMP).TrimEnd('\')
if (![IO.Path]::GetFullPath($Evidence).StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase)) {throw 'Evidence must be runner temp'}
$work=Join-Path $root 'melos-real-audio-work'
$null=New-Item -ItemType Directory -Force $Evidence,$work
$resultFile=Join-Path $Evidence 'verified-render.json'
$summary=[ordered]@{ stock=$null; approvedSignature=$false; vendorInstalled=$false; selectedRender=$null; pcm=$false; blocker=$null }
$setup=$null
function Say([string]$line){Write-Host $line; Add-Content -LiteralPath (Join-Path $Evidence 'verified-render.txt') -Value $line}
function AssertOriginal([string]$file,[string]$manufacturer){
    $s=Get-AuthenticodeSignature -LiteralPath $file
    $simple=if($s.SignerCertificate){$s.SignerCertificate.GetNameInfo([Security.Cryptography.X509Certificates.X509NameType]::SimpleName,$false)}else{''}
    Say ('AUTH '+[IO.Path]::GetFileName($file)+' '+$s.Status+' '+$simple)
    if($s.Status -ne 'Valid' -or $simple -cne $manufacturer) {throw 'Package, catalog, or selected driver signature refused'}
}
function Readback([string]$mode,[string[]]$parameters=@()){
    $lines=@(& dotnet $probe $mode @parameters)
    $status=$LASTEXITCODE
    foreach($line in $lines){Say $line}
    return @{ status=$status; json=@($lines | Where-Object {$_.StartsWith('{')} | ForEach-Object {$_|ConvertFrom-Json}) }
}
try {
    $arch=[Runtime.InteropServices.RuntimeInformation]::OSArchitecture.ToString()
    $dest=Join-Path $work 'wav'
    & python 'qa/player-compat/fixture.py' $dest
    if($LASTEXITCODE){throw 'Synthetic WAV generation failed'}
    $bin=Join-Path $work 'bin'
    & dotnet build 'qa/real-playback-endpoint/AudioWitness/AudioWitness.csproj' -c Release -o $bin
    if($LASTEXITCODE){throw 'PCM witness could not build'}
    $probe=Join-Path $bin 'MelosQaAudioWitness.dll'
    $files=@((Join-Path $dest 'MelosQA-Tone-Alpha.wav'),(Join-Path $dest 'MelosQA-Tone-Beta.wav'))
    foreach($service in @('AudioEndpointBuilder','Audiosrv')){
        $s=Get-Service $service
        if($s.Status -ne 'Running' -and $s.StartType -ne 'Disabled'){Start-Service $service}
        if((Get-Service $service).Status -ne 'Running'){throw 'Stock Windows audio service not available, no policy changes attempted.'}
    }
    $stock=Readback selftest $files
    $summary.stock=$stock.status
    if($stock.status -eq 0) {
        $summary.pcm=$true
        $summary.selectedRender=$stock.json[0].defaultRender
        Say 'PCM_POSITIVE_STOCK: known 440Hz and 660Hz individually decoded from actual endpoint output.'
        return
    }
    if($stock.status -ne 23){throw 'Default audio exists or stock probe met another error; do not install over it.'}
    $principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if(!$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)){throw 'Standard disposable runner is not administrator; no elevation requested.'}

    $vendor='https://download.vb-audio.com/Download_CABLE/VBCABLE_Driver_Pack46.zip'
    $zip=Join-Path $work 'vb-audio-pack46.zip'
    $reply=Invoke-WebRequest -Uri $vendor -MaximumRedirection 0 -TimeoutSec 35 -OutFile $zip -PassThru
    if($reply.StatusCode -ne 200 -or (Get-Item $zip).Length -ne 1324680 -or
        (Get-FileHash $zip -Algorithm SHA256).Hash -cne 'BC44E8974191A5A2427D6C979E2DAB08DBB09925F3F435DFA2F0BA3E45B6EB90') {throw 'Official vendor bytes differ from independent discovery; stop before extracting.'}
    Say 'VB-Audio official Pack46 HTTPS direct; exact independent SHA-256 matches.'
    $pkg=Join-Path $work 'verified-pack'
    Expand-Archive -LiteralPath $zip -DestinationPath $pkg
    $install=Join-Path $pkg 'VBCABLE_Setup_x64.exe'
    $catalog=Join-Path $pkg 'vbaudio_cable64_win10.cat'
    $driver=Join-Path $pkg $(if($arch -eq 'Arm64'){'vbaudio_cable64arm_win10.sys'}elseif($arch -eq 'X64'){'vbaudio_cable64_win10.sys'}else{throw 'Unsupported witness architecture'})
    $inf=Join-Path $pkg 'vbMmeCable64_win10.inf'
    AssertOriginal $install 'BUREL VINCENT Entrepreneur individuel'
    AssertOriginal $driver 'BUREL VINCENT Entrepreneur individuel'
    AssertOriginal $catalog 'Microsoft Windows Hardware Compatibility Publisher'
    $kitRoot=Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Windows Kits/10/bin'
    $kitCandidates=@(Get-ChildItem (Join-Path $kitRoot '*/x64/signtool.exe') -File -ErrorAction SilentlyContinue| Sort-Object FullName -Descending)
    if($kitCandidates.Count -eq 0){throw 'SDK SignTool not found, cannot independently verify catalog members.'}
    $signTool=$kitCandidates[0].FullName
    if((Get-AuthenticodeSignature -LiteralPath $signTool).Status -ne 'Valid'){throw 'Local SignTool signature not valid.'}
    foreach($item in @($inf,$driver)){
        $check=@(& $signTool verify /kp /c $catalog $item)
        $exit=$LASTEXITCODE
        foreach($line in $check){Say $line}
        if($exit -ne 0){throw ('The original signed catalog did not meet Windows kernel policy for '+[IO.Path]::GetFileName($item))}
    }
    $summary.approvedSignature=$true

    # The exact vendor's ordinary visible installation entry; never click trust, license, UAC, or reboot prompts.
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    $setup=Start-Process -FilePath $install -WorkingDirectory $pkg -PassThru
    $uia=[Windows.Automation.AutomationElement]
    $own=[Windows.Automation.PropertyCondition]::new($uia::ProcessIdProperty,$setup.Id)
    $named=[Windows.Automation.PropertyCondition]::new($uia::NameProperty,'Install Driver')
    $clicked=$false
    $until=[DateTime]::UtcNow.AddSeconds(14)
    do{
        foreach($top in $uia::RootElement.FindAll([Windows.Automation.TreeScope]::Children,$own)){
            if($top.Current.Name -notmatch '(?i)VB.?Audio|VBCABLE|VB.CABLE'){continue}
            $button=$top.FindFirst([Windows.Automation.TreeScope]::Descendants,$named)
            if(!$button -or $button.Current.ProcessId -ne $setup.Id -or !$button.Current.IsEnabled -or $button.Current.IsOffscreen){continue}
            $inv=$null
            if($button.TryGetCurrentPattern([Windows.Automation.InvokePattern]::Pattern,[ref]$inv)){
                $inv.Invoke();$clicked=$true;Say 'VENDOR_INSTALL: actual signed setup, original Install Driver control only.';break
            }
        }
        if(!$clicked){Start-Sleep -Milliseconds 350}
    }while(!$clicked -and [DateTime]::UtcNow -lt $until -and !$setup.HasExited)
    if(!$clicked){
        Say 'Vendor install GUI did not expose a verified button; no synthetic button or approval clicked.'
        # The vendor setup did not expose an accessible native action on these test images.
        # Use only Windows' documented root test-device registration and signed PnP path for this exact INF.
        if(!$setup.HasExited){$null=$setup.CloseMainWindow()}
        $already=@(Get-CimInstance Win32_PnPEntity | Where-Object {$_.HardwareID -contains 'VBAudioVACWDM'})
        if($already.Count -gt 1){throw 'Unexpected duplicate vendor test devices; refuse to stage anything.'}
        if($already.Count -eq 0){
            Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

// Same non-production setup class registration used by a root-enumerated test device.
// It sets only this device's hardware ID and never configures security or signing.
public static class MelosLabVbCableDevice {
    [StructLayout(LayoutKind.Sequential)] struct DevInfo {
        public uint Size; public Guid Class; public uint DevInst; public UIntPtr Reserved;
    }
    [DllImport("setupapi.dll",SetLastError=true)] static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid guid,IntPtr parent);
    [DllImport("setupapi.dll",EntryPoint="SetupDiCreateDeviceInfoW",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool Create(IntPtr set,string name,ref Guid guid,string description,IntPtr parent,uint flags,ref DevInfo data);
    [DllImport("setupapi.dll",EntryPoint="SetupDiSetDeviceRegistryPropertyW",SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool SetProperty(IntPtr set,ref DevInfo data,uint property,byte[] bytes,uint length);
    [DllImport("setupapi.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool SetupDiCallClassInstaller(uint request,IntPtr set,ref DevInfo data);
    [DllImport("setupapi.dll",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi.dll",EntryPoint="SetupDiGetDeviceInstanceIdW",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    static extern bool Id(IntPtr set,ref DevInfo data,StringBuilder buffer,uint length,IntPtr needed);
    public static string Register() {
        var media = new Guid("4d36e96c-e325-11ce-bfc1-08002be10318");
        IntPtr set = SetupDiCreateDeviceInfoList(ref media, IntPtr.Zero);
        if(set==new IntPtr(-1)) Fail("Create device list");
        try {
            DevInfo data = new DevInfo{Size=(uint)Marshal.SizeOf<DevInfo>()};
            if(!Create(set,"MEDIA",ref media,"VB-Audio Cable (disposable playback QA)",IntPtr.Zero,1,ref data)) Fail("Make test devnode");
            byte[] hardwareId=Encoding.Unicode.GetBytes("VBAudioVACWDM\0\0");
            if(!SetProperty(set,ref data,1,hardwareId,(uint)hardwareId.Length)) Fail("Set this node's documented hardware ID");
            if(!SetupDiCallClassInstaller(0x19,set,ref data)) Fail("Standard DIF_REGISTERDEVICE");
            var answer=new StringBuilder(256);
            if(!Id(set,ref data,answer,256,IntPtr.Zero)) Fail("Read registered device ID");
            return answer.ToString();
        } finally { SetupDiDestroyDeviceInfoList(set); }
    }
    static void Fail(string name) { throw new Win32Exception(Marshal.GetLastWin32Error(),name); }
}
'@
            $id=[MelosLabVbCableDevice]::Register()
            if($id -notmatch '(?i)^ROOT\\MEDIA\\[0-9]+
    $seen=$null
    for($i=0;$i -lt 8;$i++){
        Start-Sleep -Seconds 3
        $endpoint=Readback inventory
        if($endpoint.status -eq 0 -and $endpoint.json[0].defaultRender -match 'VB.Audio|CABLE Input'){
            $seen=$endpoint.json[0].defaultRender; break
        }
    }
    if(!$seen){throw 'No active signed VB-CABLE default render endpoint within 24s; no prompts accepted, service flags, trust or reboot changed.'}
    $driverReceipt=@(Get-CimInstance Win32_PnPSignedDriver -ErrorAction Stop | Where-Object {
       $_.DriverProviderName -match 'VB-Audio' -and $_.IsSigned -and $_.DriverVersion -eq '3.5.2.0' } |
        Select-Object DeviceName,DriverProviderName,DriverVersion,IsSigned,Signer)
    if($driverReceipt.Count -eq 0){throw 'Active endpoint is visible, but installed-driver PnP identity/signature was not established.'}
    Say ('SIGNED_LOADED_DRIVER '+($driverReceipt|ConvertTo-Json -Compress))
    $summary.vendorInstalled=$true
    $summary.selectedRender=$seen
    $check=Readback selftest $files
    if($check.status -ne 0){throw ('Known WAV output mix did not prove both tones: '+$check.status)}
    $summary.pcm=$true
    Say 'PCM_POSITIVE_VERIFIED_VIRTUAL: known 440Hz and 660Hz individually decoded from actual Windows output mix on the signed virtual endpoint; no hardware speaker claim.'
}catch{
    $summary.blocker=$_.Exception.Message
    Say ('ENDPOINT_BLOCKED '+$summary.blocker)
}finally{
    $summary|ConvertTo-Json -Depth 8|Set-Content -LiteralPath $resultFile -Encoding utf8
    if($setup -and !$setup.HasExited){try {$null=$setup.CloseMainWindow()} catch {}}
    if($env:GITHUB_OUTPUT){
        ('pcm='+$summary.pcm.ToString().ToLowerInvariant())|Add-Content -LiteralPath $env:GITHUB_OUTPUT
    }
}

exit 0
){throw 'Not the expected isolated Windows root MEDIA device.'}
            Say "PNP_TEST_NODE $id (verified VB-Audio hardware ID only)"
        }
        $pnp=Join-Path $env:WINDIR 'System32/pnputil.exe'
        if((Get-AuthenticodeSignature -LiteralPath $pnp).Status -ne 'Valid'){throw 'Built-in Windows PnP utility signature could not be verified'}
        $out=@(& $pnp /add-driver $inf /install)
        $status=$LASTEXITCODE
        foreach($line in $out){Say $line}
        if($status -ne 0){throw "Unmodified Windows signed PnP installer returned $status (no forced install or restart)"}
        Say 'WINDOWS_SIGNED_PNP_INSTALL: exact vendor catalog-bound INF via normal Windows PnP.'
    }
    $seen=$null
    for($i=0;$i -lt 8;$i++){
        Start-Sleep -Seconds 3
        $endpoint=Readback inventory
        if($endpoint.status -eq 0 -and $endpoint.json[0].defaultRender -match 'VB.Audio|CABLE Input'){
            $seen=$endpoint.json[0].defaultRender; break
        }
    }
    if(!$seen){throw 'No active signed VB-CABLE default render endpoint within 24s; no prompts accepted, service flags, trust or reboot changed.'}
    $driverReceipt=@(Get-CimInstance Win32_PnPSignedDriver -ErrorAction Stop | Where-Object {
       $_.DriverProviderName -match 'VB-Audio' -and $_.IsSigned -and $_.DriverVersion -eq '3.5.2.0' } |
        Select-Object DeviceName,DriverProviderName,DriverVersion,IsSigned,Signer)
    if($driverReceipt.Count -eq 0){throw 'Active endpoint is visible, but installed-driver PnP identity/signature was not established.'}
    Say ('SIGNED_LOADED_DRIVER '+($driverReceipt|ConvertTo-Json -Compress))
    $summary.vendorInstalled=$true
    $summary.selectedRender=$seen
    $check=Readback selftest $files
    if($check.status -ne 0){throw ('Known WAV output mix did not prove both tones: '+$check.status)}
    $summary.pcm=$true
    Say 'PCM_POSITIVE_VERIFIED_VIRTUAL: known 440Hz and 660Hz individually decoded from actual Windows output mix on the signed virtual endpoint; no hardware speaker claim.'
}catch{
    $summary.blocker=$_.Exception.Message
    Say ('ENDPOINT_BLOCKED '+$summary.blocker)
}finally{
    $summary|ConvertTo-Json -Depth 8|Set-Content -LiteralPath $resultFile -Encoding utf8
    if($setup -and !$setup.HasExited){try {$null=$setup.CloseMainWindow()} catch {}}
    if($env:GITHUB_OUTPUT){
        ('pcm='+$summary.pcm.ToString().ToLowerInvariant())|Add-Content -LiteralPath $env:GITHUB_OUTPUT
    }
}

exit 0
