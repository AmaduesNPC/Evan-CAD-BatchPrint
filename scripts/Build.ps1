param([Parameter(Mandatory=$true)][string]$Acad2027Dir)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
Push-Location $root
try{
 $targets=@(@('ACAD2021','net48','24.0.0'),@('ACAD2022','net48','24.1.51000'),@('ACAD2023','net48','24.2.0'),@('ACAD2024','net48','24.3.0'),@('ACAD2025','net8.0-windows','25.0.1'),@('ACAD2026','net8.0-windows','25.1.0'),@('ACAD2025-net10','net10.0-windows','25.0.2'),@('ACAD2026-net10','net10.0-windows','25.1.1'))
 foreach($t in $targets){dotnet build Evan.csproj -c Release "-p:CadFramework=$($t[1])" "-p:CadApiVersion=$($t[2])" -o "build\$($t[0])";if($LASTEXITCODE){throw "Build failed: $($t[0])"}}
 dotnet build Evan.csproj -c Release "-p:CadDir=$Acad2027Dir" -o build\ACAD2027
 if($LASTEXITCODE){throw 'ACAD2027 build failed'}
 foreach($t in @('GstarCAD2026','ZWCAD2026')){dotnet build "ports\$t\Evan.csproj" -c Release -o "build\$t";if($LASTEXITCODE){throw "Build failed: $t"}}
}finally{Pop-Location}
