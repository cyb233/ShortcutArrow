param([string]$OutputName = 'bin/ShortcutArrow.exe')

$ErrorActionPreference = 'Stop'
$sourceRoot = Join-Path $PSScriptRoot 'src'
$outputPath = if ([System.IO.Path]::IsPathRooted($OutputName)) {
    [System.IO.Path]::GetFullPath($OutputName)
} else {
    [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot $OutputName))
}
$outputDirectory = Split-Path -Parent $outputPath
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null

$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path -LiteralPath (Join-Path $framework 'csc.exe'))) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
$manifest = Join-Path $sourceRoot 'Properties/app.manifest'
$arguments = @('/nologo', '/utf8output', '/codepage:65001', '/target:winexe', '/platform:anycpu', '/optimize+', '/warnaserror+', "/out:$outputPath", "/win32manifest:$manifest")
# 保留内嵌资源名称，供 ArrowWindow 按原名称加载。
$arguments += @('UI/MainWindow.xaml', 'Localization/Strings.en.xaml', 'Localization/Strings.zh.xaml') | ForEach-Object {
    $resourcePath = Join-Path $sourceRoot $_
    $resourceName = Split-Path -Leaf $_
    "/resource:$resourcePath,$resourceName"
}
$arguments += @('WindowsBase.dll', 'PresentationCore.dll', 'PresentationFramework.dll') | ForEach-Object {
    '/reference:' + (Join-Path $framework "WPF\$_")
}
$arguments += '/reference:' + (Join-Path $framework 'System.Xaml.dll')
$arguments += Get-ChildItem -LiteralPath $sourceRoot -Filter '*.cs' -File -Recurse | Sort-Object FullName | Select-Object -ExpandProperty FullName
& (Join-Path $framework 'csc.exe') @arguments
if ($LASTEXITCODE -ne 0) { throw "Compilation failed ($LASTEXITCODE)." }
Get-Item -LiteralPath $outputPath | Select-Object FullName, Length
