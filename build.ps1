param(
    [string]$Output = (Join-Path $PSScriptRoot 'TodaySchedule.exe')
)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$assemblies = @(
    'System.Xaml.dll', 'System.Xml.Linq.dll', 'System.IO.Compression.dll',
    'System.IO.Compression.FileSystem.dll', 'System.Web.Extensions.dll', 'System.Web.dll',
    'System.Drawing.dll', 'System.Windows.Forms.dll', 'System.Net.Http.dll',
    'System.Security.dll', 'Microsoft.CSharp.dll', 'Microsoft.VisualBasic.dll',
    'WPF\WindowsBase.dll', 'WPF\PresentationCore.dll', 'WPF\PresentationFramework.dll',
    'WPF\UIAutomationTypes.dll'
)
$references = $assemblies | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$resources = @(
    '/resource:TodaySchedule.ico,ReviewWidget.Icon.ico'
    '/resource:schedule-template.xlsx,ReviewWidget.Template.xlsx'
    '/resource:xlsx-import-spec.md,ReviewWidget.CoreSpec.md'
    '/resource:plugins\chaoxing\ReadHomework.js,ReviewWidget.ReadHomework.js'
    '/resource:plugins\chaoxing\ReadQuestions.js,ReviewWidget.ReadQuestions.js'
    '/resource:plugins\xcpc\training-template.xlsx,ReviewWidget.XcpcTemplate.xlsx'
    '/resource:plugins\xcpc\README.md,ReviewWidget.XcpcSpec.md'
)
Push-Location -LiteralPath $PSScriptRoot
try {
    $sources = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File) +
        @(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'plugins') -Filter '*.cs' -File -Recurse)
    $sourcePaths = $sources | ForEach-Object FullName
    & (Join-Path $framework 'csc.exe') /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 `
        ('/out:' + $Output) '/win32icon:TodaySchedule.ico' @references @resources `
        '/reference:Microsoft.Web.WebView2.Core.dll' '/reference:Microsoft.Web.WebView2.Wpf.dll' @sourcePaths
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed (exit $LASTEXITCODE)." }
}
finally {
    Pop-Location
}
