@echo off
rem Instaleaza LogAnalyzer din acest pachet. Clic dreapta, apoi "Run as administrator" / "Executare ca administrator".
rem Folderul se retine inainte de a schimba folderul curent.
set "LA_DIR=%~dp0"
cd /d "%SystemRoot%"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%LA_DIR%Install-LogAnalyzer.ps1" %* && (pause & exit /b 0) || (pause & exit /b 1)
