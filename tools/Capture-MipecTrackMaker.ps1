[CmdletBinding(DefaultParameterSetName = 'List')]
param(
    [Parameter(ParameterSetName = 'List')]
    [switch]$List,
    [Parameter(Mandatory, ParameterSetName = 'Capture')]
    [ValidateRange(1, 999)]
    [int]$Interface,
    [Parameter(Mandatory, ParameterSetName = 'Capture')]
    [ValidateSet('status', 'reference', 'jog-stop', 'collet', 'pickup-return', 'spindle', 'other')]
    [string]$Operation,
    [Parameter(Mandatory, ParameterSetName = 'Capture')]
    [string]$OutputDirectory,
    [Parameter(ParameterSetName = 'Capture')]
    [ValidateRange(5, 120)]
    [int]$Seconds = 30,
    [string]$DumpcapPath
)

$ErrorActionPreference = 'Stop'
if (-not $DumpcapPath) {
    $available = Get-Command dumpcap.exe -CommandType Application -ErrorAction SilentlyContinue
    $DumpcapPath = if ($available) { $available.Source } else { Join-Path $env:ProgramFiles 'Wireshark/dumpcap.exe' }
}
if (-not (Test-Path -LiteralPath $DumpcapPath -PathType Leaf)) {
    throw 'Wireshark dumpcap.exe is missing. Specify its location via -DumpcapPath.'
}
$DumpcapPath = (Resolve-Path -LiteralPath $DumpcapPath).ProviderPath
$interfaces = @(& $DumpcapPath -D)
if ($LASTEXITCODE -ne 0) { throw 'dumpcap could not enumerate capture interfaces.' }
$usbInterfaces = @($interfaces | Where-Object { $_ -match '(?i)^\s*\d+\.\s+\\\\\.\\USBPcap\d+\b' })
if ($usbInterfaces.Count -eq 0) { throw 'No USBPcap interfaces are available. Check the Wireshark USBPcap installation and permissions.' }

if ($PSCmdlet.ParameterSetName -eq 'List') {
    $usbInterfaces
    return
}

$selected = @($usbInterfaces | Where-Object { $_ -match "^\s*$Interface\." })
if ($selected.Count -ne 1) { throw "Interface $Interface is not an available USBPcap interface." }

$folder = [IO.Directory]::CreateDirectory($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory))
$timestamp = [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ', [Globalization.CultureInfo]::InvariantCulture)
$path = Join-Path $folder.FullName "mipec-trackmaker-$Operation-$timestamp.pcapng"
if (Test-Path -LiteralPath $path) { throw "Capture already exists: $path" }

"Capturing $Operation for up to $Seconds seconds on $($selected[0])."
"Capture file: $path"
& $DumpcapPath -i $Interface -a "duration:$Seconds" -a 'filesize:65536' -w $path
if ($LASTEXITCODE -ne 0) { throw 'dumpcap reported a capture error. Keep any partial capture for inspection.' }
if (-not (Test-Path -LiteralPath $path -PathType Leaf) -or (Get-Item -LiteralPath $path).Length -eq 0) {
    throw 'No capture file was produced.'
}
