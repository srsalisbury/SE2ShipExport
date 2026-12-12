@echo off
rem Repacks a .glb for a website at full detail: opaque PNG textures become JPEG (quality 92). Usage:
rem repack-web.cmd "<ship>.glb" [out folder] [--quality N]
dotnet run --project "%~dp0Repack\Repack.csproj" -c Release -- %*
if errorlevel 1 pause
