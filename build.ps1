[CmdletBinding()]
param([string]$OutputDirectory = $PSScriptRoot)

$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$appOutput = Join-Path $OutputDirectory 'VpnKey.exe'
$testOutput = Join-Path $OutputDirectory 'Tests.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) { $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
$references = @('/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Runtime.Serialization.dll')
& $compiler /nologo /target:winexe /optimize+ /platform:anycpu "/win32manifest:$PSScriptRoot\app.manifest" @references "/out:$appOutput" "$PSScriptRoot\VpnKey.cs" "$PSScriptRoot\TaskbarKey.cs"
if ($LASTEXITCODE -ne 0) { throw 'Application compilation failed' }
& $compiler /nologo /target:exe /optimize+ /main:Tests @references "/out:$testOutput" "$PSScriptRoot\VpnKey.cs" "$PSScriptRoot\TaskbarKey.cs" "$PSScriptRoot\Tests.cs"
if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed' }
& $testOutput
if ($LASTEXITCODE -ne 0) { throw 'Tests failed' }
