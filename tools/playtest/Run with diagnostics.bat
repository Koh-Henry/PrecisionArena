@echo off
rem Starts Precision Arena with performance recording turned on.
rem Reports are saved to %APPDATA%\Godot\app_userdata\Precision Arena\diagnostics
start "" "%~dp0PrecisionArena.exe" -- --diagnostics
