@echo off
setlocal
cd /d "%~dp0"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo Compilatore .NET Framework 4 non trovato.
  echo Attiva ".NET Framework 4.8" da "Attiva o disattiva funzionalita' di Windows".
  pause
  exit /b 1
)
echo Compilazione in corso...
"%CSC%" /nologo /codepage:65001 /target:winexe /optimize+ /platform:anycpu ^
  /out:TrovaDuplicati.exe ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.VisualBasic.dll ^
  TrovaDuplicati.cs Backup.cs Dispositivi.cs Confronto.cs
if errorlevel 1 (
  echo.
  echo *** Compilazione NON riuscita. Controlla i messaggi sopra. ***
  pause
  exit /b 1
)
echo.
echo Fatto! Creato TrovaDuplicati.exe
pause
