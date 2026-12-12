# Builds a self-contained studio viewer page for the newest .glb export and opens it (no web server needed).
# Usage: powershell -ExecutionPolicy Bypass -File tools\viewer-latest.ps1 [-Glb <path to .glb>] [-Web] [-NoOpen]
#   -Web   embed the light phone version (<ship>_web.glb) instead of the full one
param([string]$Glb, [switch]$Web, [switch]$NoOpen)

$folder = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'SE2ShipExport'
if (-not $Glb) {
    $all = Get-ChildItem $folder -Filter *.glb -Recurse -ErrorAction SilentlyContinue |
        Where-Object { ($_.BaseName -like '*_web') -eq [bool]$Web } | Sort-Object LastWriteTime -Descending
    $latest = $all | Select-Object -First 1
    if (-not $latest) { Write-Host "No .glb exports in $folder yet - press Shift+Minus in a cockpit first."; exit 1 }
    $Glb = $latest.FullName
}
$name = [IO.Path]::GetFileName($Glb)
$data = [Convert]::ToBase64String([IO.File]::ReadAllBytes($Glb))
$embed = "<script type=""application/octet-stream"" id=""glb"" data-name=""$([Net.WebUtility]::HtmlEncode($name))"">$data</script>"
$template = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\web\viewer.html'))
$out = Join-Path (Split-Path $Glb) ([IO.Path]::GetFileNameWithoutExtension($Glb) + ' viewer.html')
[IO.File]::WriteAllText($out, $template.Replace('<!--EMBED-->', $embed), (New-Object Text.UTF8Encoding $false))
Write-Host ("Viewer: $out ({0:0.0} MB ship)" -f ((Get-Item $Glb).Length / 1MB))
if (-not $NoOpen) { Start-Process $out }
