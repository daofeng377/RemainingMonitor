param(
    [string]$OutputDirectory = '',
    [string]$IconPath = '',
    [switch]$PortablePreview,
    [switch]$PremierLeagueTrial,
    [switch]$DualSports,
    [switch]$ListPublicSources
)
$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
$sourceNames=@('MouseBattery.cs','WidgetLayout.cs','WidgetSettings.cs','DataStatus.cs','ObservationCoverage.cs','TokenDetails.cs','DockHistory.cs','DeepSeekHistory.cs','DeepSeekChart.cs','WorkingSetTrim.cs','Nba.cs','ClientStatus.cs','AdaptiveRefresh.cs','DailyRefresh.cs','TokenHistory.cs','Typography.cs','VisualStyle.cs','WeeklyHistory.cs')
$sourceNames+='DailyTrends.cs'
$sourceNames+='DataSourceScheduler.cs'
$sourceNames+='LeagueSchedule.cs'
$sourceNames+='SportsPanel.cs'
$sourceNames+='SportsSettings.cs'
$sourceNames+='SportsScheduleCache.cs'
$sourceNames+='ChinaCalendar.cs'
$sourceNames+='SportsCrestsDialog.cs'
$sourceNames+='EspnLeagueFeed.cs'
$sourceNames+='PremierLeague.cs'
$sourceNames+='TrendChart.cs'
$sourceNames+='TrendExport.cs'
$sourceNames+='StorageTools.cs'
$sourceNames+='BackupService.cs'
$sourceNames+='WidgetHealth.cs'
$sourceNames+='DisplayPlacement.cs'
$sourceNames+='FullscreenVisibility.cs'
$sourceNames+='CornerSnapGuide.cs'
$sourceNames+='BackupCatalog.cs'
$sourceNames+='Diagnostics.cs'
$sourceNames+='IncidentHistory.cs'
$sourceNames+='IncidentHistoryDialog.cs'
$sourceNames+='ProgramRollback.cs'
$sourceNames+='ProgramRollbackWorker.cs'
$sourceNames+='DisplayItems.cs'
$sourceNames+='DisplayItemsDialog.cs'
$sourceNames+='StripItemsPopup.cs'
$sourceNames+='StripActions.cs'
$sourceNames+='DashboardDrawing.cs'
$sourceNames+=@('CatCards.cs','PixelTabby.cs','CatLandscapes.cs','CatPortraits.cs')
$sourceNames+='PeripheralDevices.cs'
$sourceNames+='PeripheralAdapters.cs'
$sourceNames+='BatteryLife.cs'
$sourceNames+='BatteryHints.cs'
$sourceNames+='SmartAlerts.cs'
$sourceNames+='Welcome.cs'
$sourceNames+='SourceModules.cs'
$sourceNames+='StartupTrace.cs'
$sourceNames+=@('PeripheralDiscovery.cs','DiscoveryViews.cs')
$sourceNames+='PeripheralGlyphs.cs'
$sourceNames+='PeripheralPicker.cs'
$sourceNames+='PortablePreview.cs'
$sourceNames+='PortableHistory.cs'
$sourceNames+='Feedback.cs'
$sourceNames+='InstallationDefaults.cs'
if($ListPublicSources){ $sourceNames; return }

$localBuildFile=Join-Path $PSScriptRoot 'LocalBuild.psd1'
$localBuild=Test-Path -LiteralPath $localBuildFile -PathType Leaf
if(!$localBuild){
    if($PremierLeagueTrial -or $DualSports){throw 'The public source bundle builds the portable preview.'}
    $PortablePreview=$true
}
if([string]::IsNullOrWhiteSpace($OutputDirectory)){
    $OutputDirectory=if($localBuild){(Import-PowerShellDataFile -LiteralPath $localBuildFile).OutputDirectory}
    else{Join-Path $project 'build'}
}
$OutputDirectory=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
if([string]::IsNullOrWhiteSpace($IconPath)){$IconPath=Join-Path $project 'MouseBattery.ico'}
$IconPath=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($IconPath)
if(!(Test-Path -LiteralPath $IconPath -PathType Leaf)){throw 'Application icon not found'}
if(!$PortablePreview){$sourceNames+='LocalInstallationDefaults.cs'}
$sourceFiles=@($sourceNames | ForEach-Object {Join-Path $PSScriptRoot $_})
$compiler=@('Framework64','Framework') | ForEach-Object {
    Join-Path $env:WINDIR "Microsoft.NET\$_\v4.0.30319\csc.exe"
} | Where-Object {Test-Path -LiteralPath $_ -PathType Leaf} | Select-Object -First 1
if(!$compiler){throw 'The Windows .NET Framework C# compiler was not found.'}
$windowsReferences=@(
    'Microsoft.NET\assembly\GAC_MSIL\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll'
    'Microsoft.NET\assembly\GAC_MSIL\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll'
    'System32\WinMetadata\Windows.Devices.winmd'
    'System32\WinMetadata\Windows.Gaming.winmd'
    'System32\WinMetadata\Windows.Storage.winmd'
    'System32\WinMetadata\Windows.System.winmd'
    'System32\WinMetadata\Windows.Foundation.winmd'
)
$deviceRefs=@($windowsReferences | ForEach-Object {
    $path=Join-Path $env:WINDIR $_
    if(!(Test-Path -LiteralPath $path -PathType Leaf)){throw "Missing Windows build dependency: $path"}
    '/reference:'+$path
})
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
$output=Join-Path $OutputDirectory $(if($PortablePreview){'余量监控预览.exe'}else{'MouseBattery.exe'})
$entry=if($PortablePreview){@('/main:PortablePreview','/define:PORTABLE_PREVIEW')}else{@('/main:Program')}
$trialResources=@()
if($DualSports){$entry=@($entry)+@('/define:DUAL_SPORTS')}
elseif($PremierLeagueTrial){$entry=@($entry)+@('/define:PREMIER_LEAGUE_TRIAL')}
if($DualSports -or $PremierLeagueTrial){
    $logos=@(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'premier-league-logos') -Filter '*.png' -File)
    if($logos.Count -ne 20){throw 'The Premier League trial must contain all 20 club crests'}
    $trialResources=@($logos | ForEach-Object {"/resource:$($_.FullName),RemainingMonitor.PremierLeagueLogos.$($_.Name)"})
    if($DualSports){
        $crestAudit=Join-Path $PSScriptRoot 'premier-league-logos\crest-audit-catalog.jpg'
        $trialResources+=("/resource:"+$crestAudit+",RemainingMonitor.PremierLeagueLogos.crest-audit-catalog.jpg")
    }
}
$manifest = Join-Path $PSScriptRoot 'deployment\Widget.manifest'
$nbaResources=@()
if(!$PortablePreview -or $DualSports -or $PremierLeagueTrial){
    $logoFiles=@(Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'nba-logos') -Filter '*.png' -File)
    if($logoFiles.Count -ne 30){throw 'The NBA directory must contain all 30 official primary logos'}
    $nbaResources=@($logoFiles | ForEach-Object {"/resource:$($_.FullName),RemainingMonitor.NbaLogos.$($_.Name)"})
}
$holidayResource="/resource:"+(Join-Path $PSScriptRoot 'china-holidays.json')+",RemainingMonitor.ChinaHolidays.json"
$blossomResources=@()
if(!$PortablePreview){
    $blossomResources=@('Black','White' | ForEach-Object {
        $name="OAI_OpenAI-Blossom_$_.png"
        '/resource:'+(Join-Path $PSScriptRoot "openai-blossom\$name")+",RemainingMonitor.OpenAI.$name"
    })
}
& $compiler /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ $entry ("/win32manifest:"+$manifest) ("/win32icon:"+$IconPath) ("/resource:"+$IconPath+",RemainingMonitor.AppIcon.ico") ("/out:"+$output) /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll $deviceRefs $nbaResources $trialResources $blossomResources $holidayResource $sourceFiles
if($LASTEXITCODE -ne 0){throw 'Widget compilation failed'}
if($PortablePreview){Write-Output $output;return}
$rollbackOutput=Join-Path $OutputDirectory '回退上一版.exe'
& $compiler /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ /main:ProgramRollbackWorker ("/win32icon:"+$IconPath) ("/out:"+$rollbackOutput) /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll $deviceRefs $sourceFiles
if($LASTEXITCODE -ne 0){throw 'Program rollback helper compilation failed'}
$syncOutput=Join-Path $OutputDirectory 'GptSync.exe'
& $compiler /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ ("/win32icon:"+$IconPath) ("/out:"+$syncOutput) /reference:System.Windows.Forms.dll (Join-Path $PSScriptRoot 'GptSync.cs')
if($LASTEXITCODE -ne 0){throw 'Sync helper compilation failed'}
Write-Output $output
Write-Output $syncOutput
Write-Output $rollbackOutput
