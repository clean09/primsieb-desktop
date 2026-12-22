@echo off
rem Baut PrimSieb als eine einzige, eigenstaendige PrimSieb.exe (.NET ist eingebaut, nichts muss installiert werden).
rem Ergebnis: ..\PrimSieb_Programm\PrimSieb.exe
cd /d "%~dp0"
dotnet publish -c Release -o "..\PrimSieb_Programm" || (pause & exit /b 1)
rmdir /s /q bin obj 2>nul
echo.
echo Fertig: %~dp0..\PrimSieb_Programm\PrimSieb.exe
pause
