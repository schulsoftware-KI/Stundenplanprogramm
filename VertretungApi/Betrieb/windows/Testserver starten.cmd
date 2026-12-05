@echo off
rem Stundenplan - lokaler Testserver (LT, Entscheidung 437): startet Server\starten.ps1 mit Windows PowerShell.
rem Ohne Installation, nur auf diesem Rechner (http://localhost:5080), nur Testdaten.
rem Schalter werden weitergereicht, z. B. in der Eingabeaufforderung:  "Testserver starten.cmd" -Port 5090
chcp 65001 >nul
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Server\starten.ps1" %*
if errorlevel 1 pause
