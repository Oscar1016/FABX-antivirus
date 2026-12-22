# Adds up the Cobertura files of several test projects and prints one Markdown table: how many lines of each FABX program the
# tests ran. A line counts once, however many projects ran it. Only the product is counted, not the tests nor the libraries.
param(
    [Parameter(Mandatory)] [string] $Folder
)
$ErrorActionPreference = 'Stop'

$product = 'FABX.Core', 'FABX.Service', 'FABX.Ui', 'FABX.Tray', 'FABX.Approve', 'FABX.FakeStealer'
$files = @(Get-ChildItem -LiteralPath $Folder -Recurse -File -Filter '*.cobertura.xml')
if ($files.Count -eq 0) { throw "There is no .cobertura.xml file in $Folder" }

$programs = @{}   # program -> @{ 'file|line' = was it run? }
foreach ($file in $files) {
    $xml = New-Object System.Xml.XmlDocument
    $xml.XmlResolver = $null
    $xml.Load($file.FullName)
    foreach ($package in $xml.SelectNodes('/coverage/packages/package')) {
        $module = $package.GetAttribute('name') -replace '\.(dll|exe)$'
        $name = $product | Where-Object { $_ -eq $module }   # -eq and the keys of @{} do not mind upper or lower case
        if (-not $name) { continue }
        if (-not $programs.ContainsKey($name)) { $programs[$name] = @{} }
        $lines = $programs[$name]
        foreach ($class in $package.SelectNodes('classes/class')) {
            $source = $class.GetAttribute('filename')
            foreach ($line in $class.SelectNodes('lines/line')) {
                $key = $source + '|' + $line.GetAttribute('number')
                $lines[$key] = [bool]$lines[$key] -or ([long]$line.GetAttribute('hits') -gt 0)
            }
        }
    }
}
if ($programs.Count -eq 0) { throw 'The coverage files hold no FABX program' }

function Format-Row([string] $name, [int] $run, [int] $all) {
    $percent = if ($all -eq 0) { 0 } else { 100.0 * $run / $all }
    '| {0} | {1} | {2} | {3} % |' -f $name, $run, $all, $percent.ToString('0.0', [cultureinfo]::InvariantCulture)
}

'### Test coverage (only the tests that need no administrator)'
''
'| Program | Lines run | Lines | Coverage |'
'|---|---:|---:|---:|'
$totalRun = 0
$totalAll = 0
foreach ($name in $programs.Keys | Sort-Object) {
    $all = $programs[$name].Count
    $run = @($programs[$name].Values | Where-Object { $_ }).Count
    $totalRun += $run
    $totalAll += $all
    Format-Row $name $run $all
}
Format-Row '**Total**' $totalRun $totalAll
''
'The real freezing, the firewall and the install are tested by the administrator and install tests, which are not counted here.'
