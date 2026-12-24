@echo off
rem Dezinstaleaza LogAnalyzer (datele si probele nu se sterg). Clic dreapta, apoi "Executare ca administrator".
rem Folderul se retine inainte de a schimba folderul curent.
set "LA_DIR=%~dp0"
cd /d "%SystemRoot%"
rem Totul pe o singura linie: scriptul sterge chiar folderul in care se afla acest fisier.
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%LA_DIR%Uninstall-LogAnalyzer.ps1" %* && (pause & exit /b 0) || (pause & exit /b 1)
