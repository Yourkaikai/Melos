@echo off
setlocal
if not defined MELOS_SPIKE4_SOURCE exit /b 64
if not defined MELOS_SPIKE4_BUILD exit /b 64
if not defined MELOS_SPIKE4_VSROOT exit /b 64
call "%MELOS_SPIKE4_VSROOT%\Common7\Tools\VsDevCmd.bat" -arch=x64 -host_arch=x64 -no_logo || exit /b 2
pushd "%MELOS_SPIKE4_BUILD%" || exit /b 2
cl /nologo /std:c++20 /MT /DUNICODE /D_UNICODE /D_WIN32_WINNT=0x0A00 /W4 /EHsc /O2 /Fe:Spike4Host.exe "%MELOS_SPIKE4_SOURCE%\host.cpp" advapi32.lib || exit /b 2
rc /nologo /d _WIN32_WINNT=0x0A00 /fo settings.res "%MELOS_SPIKE4_SOURCE%\settings.rc" || exit /b 2
cl /nologo /std:c++20 /MT /DUNICODE /D_UNICODE /D_WIN32_WINNT=0x0A00 /W4 /EHsc /O2 /Fe:Spike4Settings.exe "%MELOS_SPIKE4_SOURCE%\settings.cpp" "%MELOS_SPIKE4_SOURCE%\memo-provider.cpp" settings.res /link /SUBSYSTEM:WINDOWS user32.lib shell32.lib comctl32.lib uiautomationcore.lib ole32.lib oleaut32.lib || exit /b 2
cl /nologo /std:c++20 /MT /DUNICODE /D_UNICODE /D_WIN32_WINNT=0x0A00 /W4 /EHsc /O2 /LD /Fe:Spike4UiaProbe.dll "%MELOS_SPIKE4_SOURCE%\uia-probe.cpp" ole32.lib oleaut32.lib user32.lib || exit /b 2
popd
