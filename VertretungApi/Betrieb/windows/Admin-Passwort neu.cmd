@echo off
rem Stundenplan - lokaler Testserver: neues Startpasswort fuer das Konto admin.
rem Laeuft der Testserver schon, wird nur das Passwort neu gesetzt; sonst startet er danach in diesem Fenster.
chcp 65001 >nul
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Server\starten.ps1" -NeuesAdminPasswort %*
pause
