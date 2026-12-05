$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$stage=Join-Path $root ('build\pack-'+[Guid]::NewGuid().ToString('N'))
$dist=Join-Path $root 'dist'
New-Item -ItemType Directory -Force $stage,$dist|Out-Null
function Copy-Target($target,$destination){
 New-Item -ItemType Directory -Force $destination|Out-Null
 foreach($f in @('Evan.dll','PdfSharp.dll','Evan.deps.json')){
  $src=Join-Path $root "build\$target\$f"
  if(Test-Path $src){Copy-Item $src $destination}else{if($f -ne 'Evan.deps.json'){throw "Missing $src"}}
 }
}
$payload=Join-Path $stage 'payload'
New-Item -ItemType Directory $payload|Out-Null
foreach($t in @('ACAD2021','ACAD2022','ACAD2023','ACAD2024','ACAD2025','ACAD2026','ACAD2025-net10','ACAD2026-net10','ACAD2027')){Copy-Target $t (Join-Path $payload $t)}
Copy-Item "$root\LICENSE" "$payload\LICENSE-BPPlot.txt"
Copy-Item "$root\licenses\PDFsharp-LICENSE.txt" "$payload\LICENSE-PDFsharp.txt"
Copy-Item "$root\README.md" "$payload\README.txt"
$zip=Join-Path $stage 'payload.zip'
Compress-Archive -Path "$payload\*" -DestinationPath $zip
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /target:exe /platform:x64 /optimize+ "/out:$dist\Evan_2.1.4_Test_Setup.exe" "/resource:$zip,payload.zip" /r:System.Windows.Forms.dll /r:System.Xml.Linq.dll /r:System.IO.Compression.dll /r:System.Core.dll "$root\installer\Setup.cs"
if($LASTEXITCODE){throw 'Installer build failed'}
foreach($t in @('GstarCAD2026','ZWCAD2026')){
 $d=Join-Path $stage $t;Copy-Target $t $d
 Copy-Item "$payload\LICENSE-BPPlot.txt","$payload\LICENSE-PDFsharp.txt","$payload\README.txt" $d
 Compress-Archive -Path "$d\*" -DestinationPath "$dist\Evan-2.1.4-$t-TEST.zip" -Force
}
Get-ChildItem $dist -File|Get-FileHash


