"""Generate Windows Setup's official unattend file for a disposable local Enterprise Eval VM."""
from pathlib import Path
import secrets
import string
import sys
from xml.sax.saxutils import escape

d=Path(sys.argv[1])
if not d.exists() or not d.parent.name.startswith("own-melos-win10-eval-"):
    raise RuntimeError("Refuse to generate anything outside the disposable guest staging tree")
pw = "A8!" + "".join(secrets.choice(string.ascii_letters + string.digits) for _ in range(24))
attrs='processorArchitecture="amd64" publicKeyToken="31bf3856ad364e35" language="neutral" versionScope="nonSxS"'
copy_hook=r'cmd.exe /d /c for %i in (D E F G H I J K L M) do @if exist %i:\MELOSQA.TAG copy /y %i:\ShellQA.cmd "%ProgramData%\Microsoft\Windows\Start Menu\Programs\Startup\MelosQABoot.cmd"'
patch_hook=r'cmd.exe /d /c for %i in (D E F G H I J K L M) do @if exist %i:\MELOSQA.TAG call %i:\RegisterQAPatch.cmd'
xml=f"""<?xml version="1.0" encoding="utf-8"?>
<unattend xmlns="urn:schemas-microsoft-com:unattend" xmlns:wcm="http://schemas.microsoft.com/WMIConfig/2002/State">
    <settings pass="windowsPE">
        <component name="Microsoft-Windows-International-Core-WinPE" {attrs}>
            <SetupUILanguage><UILanguage>en-US</UILanguage></SetupUILanguage>
            <InputLocale>en-US</InputLocale><SystemLocale>en-US</SystemLocale><UILanguage>en-US</UILanguage><UserLocale>en-US</UserLocale>
        </component>
        <component name="Microsoft-Windows-Setup" {attrs}>
            <DiskConfiguration>
                <Disk wcm:action="add">
                    <DiskID>0</DiskID><WillWipeDisk>true</WillWipeDisk>
                    <CreatePartitions>
                        <CreatePartition wcm:action="add"><Order>1</Order><Type>Primary</Type><Size>538</Size></CreatePartition>
                        <CreatePartition wcm:action="add"><Order>2</Order><Type>Primary</Type><Extend>true</Extend></CreatePartition>
                    </CreatePartitions>
                    <ModifyPartitions>
                        <ModifyPartition wcm:action="add"><Order>1</Order><PartitionID>1</PartitionID><Label>System</Label><Format>NTFS</Format><Active>true</Active></ModifyPartition>
                        <ModifyPartition wcm:action="add"><Order>2</Order><PartitionID>2</PartitionID><Label>WIN10EVAL</Label><Format>NTFS</Format><Letter>C</Letter></ModifyPartition>
                    </ModifyPartitions>
                </Disk>
                <WillShowUI>OnError</WillShowUI>
            </DiskConfiguration>
            <ImageInstall>
                <OSImage>
                    <InstallFrom><MetaData wcm:action="add"><Key>/IMAGE/NAME</Key><Value>Windows 10 Enterprise Evaluation</Value></MetaData></InstallFrom>
                    <InstallTo><DiskID>0</DiskID><PartitionID>2</PartitionID></InstallTo>
                    <WillShowUI>OnError</WillShowUI>
                </OSImage>
            </ImageInstall>
            <UserData><AcceptEula>true</AcceptEula><FullName>Melos QA</FullName><Organization>Disposable Windows Evaluation Lab</Organization></UserData>
        </component>
    </settings>
    <settings pass="specialize">
        <component name="Microsoft-Windows-Shell-Setup" {attrs}>
            <ComputerName>MELOS-QA-10</ComputerName><TimeZone>UTC</TimeZone>
        </component>
        <component name="Microsoft-Windows-Deployment" {attrs}>
            <RunSynchronous><RunSynchronousCommand wcm:action="add">
                <Order>1</Order><Description>Attach owned runtime inspection at first interactive login</Description>
                <Path>{escape(copy_hook)}</Path>
            </RunSynchronousCommand></RunSynchronous>
        </component>
    </settings>
    <settings pass="oobeSystem">
        <component name="Microsoft-Windows-International-Core" {attrs}>
            <InputLocale>en-US</InputLocale><SystemLocale>en-US</SystemLocale><UILanguage>en-US</UILanguage><UserLocale>en-US</UserLocale>
        </component>
        <component name="Microsoft-Windows-Shell-Setup" {attrs}>
            <OOBE><HideEULAPage>true</HideEULAPage><HideOnlineAccountScreens>true</HideOnlineAccountScreens>
                <HideWirelessSetupInOOBE>true</HideWirelessSetupInOOBE><ProtectYourPC>3</ProtectYourPC></OOBE>
            <UserAccounts><LocalAccounts>
                <LocalAccount wcm:action="add"><Name>MelosLabTester</Name><DisplayName>Melos Local QA</DisplayName>
                    <Group>Users</Group><Password><Value>{pw}</Value><PlainText>true</PlainText></Password></LocalAccount>
                <LocalAccount wcm:action="add"><Name>MelosLabSupervisor</Name><DisplayName>Melos Lab Supervisor</DisplayName>
                    <Group>Administrators</Group><Password><Value>{pw}Lab-7</Value><PlainText>true</PlainText></Password></LocalAccount>
            </LocalAccounts></UserAccounts>
            <AutoLogon>
                <Password><Value>{pw}</Value><PlainText>true</PlainText></Password>
                <Enabled>true</Enabled><LogonCount>2</LogonCount><Username>MelosLabTester</Username>
            </AutoLogon>
        </component>
    </settings>
</unattend>
"""
(d/"Autounattend.xml").write_bytes(xml.replace("\n", "\r\n").encode("utf-8"))
(d/"MELOSQA.TAG").write_text("Owned disconnected disposable regression guest", encoding="ascii")
start=r"""@echo off
setlocal
for %%d in (D E F G H I J K L M) do if exist %%d:\MELOSQA.TAG (
  "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -Command "& ([ScriptBlock]::Create([IO.File]::ReadAllText('%%d:\Guest.ps1'))) '%%d:\.'" -FixtureDrive "%%d:\."
  exit /b
)
"""
(d/"ShellQA.cmd").write_bytes(start.replace("\n", "\r\n").encode("ascii"))

register=r"""@echo off
setlocal
if /I not "%COMPUTERNAME%"=="MELOS-QA-10" exit /b 121
if not exist "%~dp0MELOSQA.TAG" exit /b 122
copy /y "%~dp0Patch.ps1" "%SystemRoot%\MelosDisposableQAPatch.ps1" >nul
copy /y "%~dp0ApplyQAPatch.cmd" "%SystemRoot%\ApplyQAPatch.cmd" >nul
schtasks.exe /Create /TN MelosDisposableOfficialPatchQA /SC ONLOGON /RU SYSTEM /RL HIGHEST /TR C:\Windows\ApplyQAPatch.cmd /F
"""
apply=r"""@echo off
setlocal
if /I not "%COMPUTERNAME%"=="MELOS-QA-10" exit /b 123
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -Command "& ([ScriptBlock]::Create([IO.File]::ReadAllText('C:\Windows\MelosDisposableQAPatch.ps1')))"
"""
(d/"RegisterQAPatch.cmd").write_bytes(register.replace("\n", "\r\n").encode("ascii"))
(d/"ApplyQAPatch.cmd").write_bytes(apply.replace("\n", "\r\n").encode("ascii"))
