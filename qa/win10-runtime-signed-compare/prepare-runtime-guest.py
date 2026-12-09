"""Add a two-file admin installation witness to the existing sealed disposable Win10 test image."""
import sys
from pathlib import Path
from xml.sax.saxutils import escape
d=Path(sys.argv[1])
if not d.parent.name.startswith("own-melos-win10-eval-"):
    raise RuntimeError("Only the isolated guest medium is authorized")
p=d/"Autounattend.xml"
xml=p.read_text(encoding="utf-8")
original='</RunSynchronousCommand></RunSynchronous>'
if xml.count(original)!=1: raise RuntimeError("base answer anchor drift")
cmd=r'cmd.exe /d /c for %i in (D E F G H I J K L M) do @if exist %i:\SetupRuntimeLab.cmd call %i:\SetupRuntimeLab.cmd %i:'
xml=xml.replace(original,'</RunSynchronousCommand><RunSynchronousCommand wcm:action="add"><Order>2</Order>'
                '<Description>Prepare isolated Microsoft-signed runtime comparison</Description>'
                f'<Path>{escape(cmd)}</Path></RunSynchronousCommand></RunSynchronous>')
p.write_bytes(xml.replace("\n","\r\n").encode("utf-8"))
bootstrap=r"""@echo off
setlocal
set "lab=%ProgramData%\OwnMelosRuntimeLab"
mkdir "%lab%" 2>nul
icacls "%lab%" /inheritance:r /grant:r "*S-1-5-18:(OI)(CI)F" "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-32-545:(OI)(CI)RX" >nul
if errorlevel 1 exit /b 8
mkdir "%lab%\Signals" 2>nul
icacls "%lab%\Signals" /grant "*S-1-5-32-545:(OI)(CI)M" >nul
copy /y "%~1\AdminRuntime.ps1" "%lab%\AdminRuntime.ps1" >nul
copy /y "%~1\AdminRunner.cmd" "%lab%\AdminRunner.cmd" >nul
schtasks /Create /TN OwnMelosRuntimeLab /SC ONSTART /RU SYSTEM /TR "%lab%\AdminRunner.cmd" /F >nul
schtasks /Run /TN OwnMelosRuntimeLab >nul
exit /b 0
"""
runner=r"""@echo off
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%ProgramData%\OwnMelosRuntimeLab\AdminRuntime.ps1"
exit /b
"""
(d/"SetupRuntimeLab.cmd").write_bytes(bootstrap.replace("\n","\r\n").encode("ascii"))
(d/"AdminRunner.cmd").write_bytes(runner.replace("\n","\r\n").encode("ascii"))
