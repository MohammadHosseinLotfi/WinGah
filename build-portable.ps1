# Builds ultra-light (~1-2 MB) portable single-file WinGah.exe (uses installed .NET 9 Desktop Runtime)
$ErrorActionPreference = "Stop"
dotnet publish "src\WinGah\WinGah.csproj" `
    -c Release `
    -r win-x64 `
    --self-contained false `
    -p:PublishSingleFile=true `
    -p:EnableSingleFileAnalyzer=false `
    -p:_RequiresILLinkPack=false `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o "publish\portable"
Write-Host ""
Write-Host "Portable WinGah.exe created at: publish\portable\WinGah.exe" -ForegroundColor Cyan
Get-Item "publish\portable\WinGah.exe" | Select-Object Name, @{N='SizeKB';E={[math]::Round($_.Length/1KB,1)}}
