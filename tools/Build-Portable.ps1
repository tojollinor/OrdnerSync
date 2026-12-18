param([string]$Dotnet = 'dotnet')
$ErrorActionPreference = 'Stop'
$projectRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Push-Location $projectRoot
try {
    [xml]$properties = Get-Content -LiteralPath (Join-Path $projectRoot 'Directory.Build.props')
    $version = [string]$properties.Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Ungültige Versionsnummer.' }
    $artifactRoot = Join-Path $projectRoot 'artifacts'
    $packageRoot = Join-Path $artifactRoot "OrdnerSync-$version"
    & $Dotnet build OrdnerSync.sln -c Release -m:1 -p:UseSharedCompilation=false
    if ($LASTEXITCODE -ne 0) { throw 'Build fehlgeschlagen.' }
    & $Dotnet run --project tests/OrdnerSync.Tests -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Funktionstests fehlgeschlagen.' }
    & $Dotnet run --project tests/OrdnerSync.UiSmoke -c Release --no-build
    if ($LASTEXITCODE -ne 0) { throw 'Oberflächenprüfung fehlgeschlagen.' }
    foreach ($part in @(@{Project='KassenSync.App';Directory='app'},@{Project='KassenSync.Service';Directory='service'})) {
        & $Dotnet publish "src/$($part.Project)/$($part.Project).csproj" -c Release -r win-x64 --self-contained true -p:UseSharedCompilation=false -p:DebugType=None -p:DebugSymbols=false -o (Join-Path $packageRoot $part.Directory)
        if ($LASTEXITCODE -ne 0) { throw "Paket $($part.Project) fehlgeschlagen." }
    }
    Copy-Item -LiteralPath (Join-Path $projectRoot 'docs/UPDATE-0.4.0.md') -Destination (Join-Path $packageRoot 'Updatehinweise.md')
    @"
OrdnerSync $version – Windows x64

app\OrdnerSync.App.exe startet die Oberfläche.
service\OrdnerSync.Service.exe ist der zugehörige Windows-Dienst.
Beide enthalten die benötigte .NET-Laufzeit.

Dieses ZIP ist ein geprüftes Programm-Paket, kein automatischer Installer.
Eine vorhandene Installation wird durch Entpacken nicht verändert.
Für die normale Installation ist der OrdnerSync-Setup-Installer aus dem Release-Workflow vorgesehen.
Oberfläche und Dienst müssen gemeinsam auf dieselbe Version aktualisiert werden.
Der bestehende Datenordner unter %ProgramData%\OrdnerSync bleibt erhalten.

Neue Optionen: Jobs → Kopierregeln, Konflikte und Sicherheit.
Vorschau, Entscheidungen und Sicherungen: Abgleich und Konflikte.
Weitere Bedien- und Prüfhinweise: Updatehinweise.md.
"@ | Set-Content -LiteralPath (Join-Path $packageRoot 'Liesmich.txt') -Encoding UTF8
    $zipPath = Join-Path $artifactRoot "OrdnerSync-$version-win-x64.zip"
    Compress-Archive -Path (Join-Path $packageRoot '*') -DestinationPath $zipPath -Force
    $checksum = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
    "$checksum  $([IO.Path]::GetFileName($zipPath))" | Set-Content -LiteralPath "$zipPath.sha256" -Encoding ASCII
    Write-Output "Erstellt: $zipPath"
} finally { Pop-Location }
