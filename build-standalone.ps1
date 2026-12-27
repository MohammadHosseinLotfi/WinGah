# Builds fully self-contained single-file WinGah.exe (requires no .NET runtime on target Windows PCs)
$ErrorActionPreference = "Stop"
dotnet publish "src\WinGah\WinGah.csproj" `
    -c Release `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o "publish\standalone"
Write-Host ""
Write-Host "Standalone WinGah.exe created at: publish\standalone\WinGah.exe" -ForegroundColor Cyan
Get-Item "publish\standalone\WinGah.exe" | Select-Object Name, @{N='SizeMB';E={[math]::Round($_.Length/1MB,2)}}
