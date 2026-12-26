param(
    [Parameter(Mandatory)] [string] $Package,
    [Parameter(Mandatory)] [version] $ExpectedVersion,
    [Parameter(Mandatory)] [ValidateSet('x64', 'Intel')] [string] $ExpectedPlatform
)

$ErrorActionPreference = 'Stop'
$packagePath = (Resolve-Path -LiteralPath $Package).Path
$engine = $database = $summary = $view = $record = $null
try {
    $engine = New-Object -ComObject WindowsInstaller.Installer
    $database = $engine.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $engine, @($packagePath, 0))
    $summary = $database.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $database, @(0))
    $template = $summary.GetType().InvokeMember('Property', 'GetProperty', $null, $summary, @(7))
    $platform = ($template -split ';', 2)[0]
    if (!$platform) { $platform = 'Intel' }

    $query = 'SELECT `Value` FROM `Property` WHERE `Property` = ''ProductVersion'''
    $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @($query))
    [void]$view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null)
    $record = $view.GetType().InvokeMember('Fetch', 'InvokeMethod', $null, $view, $null)
    $version = [version]$record.GetType().InvokeMember('StringData', 'GetProperty', $null, $record, @(1))
    # Windows Installer compares the first three ProductVersion fields.
    if ($version.ToString(3) -ne $ExpectedVersion.ToString(3) -or $platform -ne $ExpectedPlatform) {
        throw "Unexpected Windows Installer ProductVersion or platform ($version, $platform)."
    }
} finally {
    foreach ($entry in @($record, $view, $summary, $database, $engine)) {
        if ($null -ne $entry) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($entry) }
    }
}
