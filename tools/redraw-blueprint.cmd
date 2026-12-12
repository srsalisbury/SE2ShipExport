@echo off
rem Draws an export's blueprint again with the settings in Documents\SE2ShipExport\blueprint.json (no game needed).
rem Usage: redraw-blueprint.cmd "<export folder>" [--blocks N] [--settings <blueprint.json>]
dotnet run --project "%~dp0Redraw\Redraw.csproj" -c Release -- %*
if errorlevel 1 pause
