$ErrorActionPreference = "Stop"

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root "dist"
if (-not (Test-Path $dist)) {
    New-Item -ItemType Directory -Path $dist | Out-Null
}

$csc = Get-ChildItem "C:\Windows\Microsoft.NET\Framework64\v4.*\csc.exe" -ErrorAction Stop |
    Sort-Object FullName -Descending |
    Select-Object -First 1 -ExpandProperty FullName

$outExe = Join-Path $dist "UniversalCut.exe"

$sources = @(
    (Join-Path $root "Program.cs"),
    (Join-Path $root "Models.cs"),
    (Join-Path $root "CorelConnector.cs"),
    (Join-Path $root "CorelCutTools.cs"),
    (Join-Path $root "FileImporters.cs"),
    (Join-Path $root "CutProcessor.cs"),
    (Join-Path $root "PlotterTransport.cs"),
    (Join-Path $root "PreviewControl.cs"),
    (Join-Path $root "MainForm.cs")
)

Write-Host "Building with: $csc"
& $csc /nologo /target:winexe /platform:anycpu /optimize+ `
    /out:$outExe `
    /r:System.dll `
    /r:System.Core.dll `
    /r:System.Drawing.dll `
    /r:System.Windows.Forms.dll `
    /r:System.Xml.dll `
    /r:Microsoft.CSharp.dll `
    $sources

if ($LASTEXITCODE -ne 0) {
    throw "Build failed with exit code $LASTEXITCODE"
}

Write-Host "Built: $outExe ($((Get-Item $outExe).Length) bytes)"
