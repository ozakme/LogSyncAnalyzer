# LogSync v5 yayın betiği.
# Tek dosyaya sıkıştırıp çalışırken %TEMP%'e açan (self-extract) paketler güvenlik yazılımlarında
# şüpheli görünür; bu yüzden klasör tabanlı, sıkıştırmasız, self-contained çıktı üretilir.
param(
    [string[]] $Runtimes = @('win-x64', 'win-arm64'),
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'src\LogSync.App\LogSync.App.csproj'
$outRoot = Join-Path $root 'publish\v5'

dotnet test (Join-Path $root 'LogSyncAnalyzer.sln') -c $Configuration --filter 'Category!=Perf' -nologo
if ($LASTEXITCODE -ne 0) { throw 'Testler başarısız; yayın durduruldu.' }

foreach ($rid in $Runtimes) {
    $out = Join-Path $outRoot $rid
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    dotnet publish $project -c $Configuration -r $rid --self-contained true `
        -p:PublishSingleFile=false -p:PublishReadyToRun=true -p:DebugType=none -o $out -nologo
    if ($LASTEXITCODE -ne 0) { throw "Publish başarısız: $rid" }

    $zip = Join-Path $outRoot "LogSyncAnalyzer-v5-$rid.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
    Write-Host "Hazır: $zip"
}
