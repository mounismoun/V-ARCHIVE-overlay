[CmdletBinding()]
param([switch]$SkipRestore,[switch]$SkipZip,[switch]$SkipInstaller)
$ErrorActionPreference='Stop'
$root=(Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $root
try {
    if (Test-Path '.tools/dotnet/dotnet.exe') {
        $env:DOTNET_ROOT=Join-Path $root '.tools/dotnet'
        $env:PATH="$env:DOTNET_ROOT;$env:PATH"
        $env:DOTNET_CLI_HOME=Join-Path $root '.tools/home'
        $env:NUGET_PACKAGES=Join-Path $root '.tools/nuget'
    }
    $env:DOTNET_CLI_TELEMETRY_OPTOUT=1
    $env:DOTNET_NOLOGO=1
    & "$PSScriptRoot/Prepare-Data.ps1"
    if (-not $SkipRestore) {
        dotnet restore tests/VTrack.Tests.csproj -p:SelfContained=true --source https://api.nuget.org/v3/index.json
        if ($LASTEXITCODE) {throw 'NuGet restore failed'}
    }
    dotnet build tests/VTrack.Tests.csproj -c Release -p:SelfContained=true --no-restore
    if ($LASTEXITCODE) {throw 'Build failed'}
    $tests = './tests/bin/Release/net10.0-windows10.0.22000.0/win-x64/VTrack.Tests.exe'
    & $tests
    if ($LASTEXITCODE) {throw 'Test failure'}
    & $tests --cues
    if ($LASTEXITCODE) {throw 'Lobby OCR test failure'}
    & $tests --battle-ocr
    if ($LASTEXITCODE) {throw 'Round/summary OCR test failure'}
    & $tests --team
    if ($LASTEXITCODE) {throw 'Team match OCR test failure'}
    $version=([xml](Get-Content -Raw -LiteralPath 'src/VTrack.csproj')).Project.PropertyGroup.Version
    $base="VTrack-$version-win-x64"
    $folder=Join-Path $root "dist/$base"
    dotnet publish src/VTrack.csproj -c Release -r win-x64 --self-contained true --no-restore -p:DebugType=None -p:DebugSymbols=false -o $folder
    if ($LASTEXITCODE) {throw 'Publish failed. Close VTrack and retry.'}
    $packages=$env:NUGET_PACKAGES
    if (!$packages) { $packages=(Get-Content -LiteralPath 'src/obj/project.assets.json' -Raw | ConvertFrom-Json).packageFolders.PSObject.Properties.Name | Select-Object -First 1 }
    $licenses=Join-Path $folder 'Licenses'
    New-Item -ItemType Directory -Path $licenses -Force | Out-Null
    foreach ($pkg in 'microsoft.ml.onnxruntime','microsoft.netcore.app.runtime.win-x64','microsoft.windowsdesktop.app.runtime.win-x64') {
        $pkgpath=Get-ChildItem -Path (Join-Path $packages $pkg) -Directory | Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if ($pkgpath) {
            foreach ($source in Get-ChildItem -LiteralPath $pkgpath.FullName -File | Where-Object { $_.Name -match '(?i)^(license|third.*notices)' }) {
                Copy-Item -LiteralPath $source.FullName -Destination (Join-Path $licenses "$pkg-$($source.Name)")
            }
        }
    }
    Copy-Item -LiteralPath 'QUICKSTART.txt','INGAME-TEST.txt' -Destination $folder
    $license = Join-Path $folder 'LICENSE.txt'
    if (!(Test-Path -LiteralPath $license) -or (Get-FileHash -LiteralPath $license).Hash -ne (Get-FileHash -LiteralPath 'LICENSE').Hash) {
        throw 'The published GPL license is missing or differs from LICENSE.'
    }
    if (!$SkipZip -or !$SkipInstaller) {
        # Refuse to include any local credentials, screenshots or play history left in the output folder.
        $files = 'VTrack.exe','createdump.exe','VTrack.deps.json','VTrack.runtimeconfig.json','QUICKSTART.txt','INGAME-TEST.txt','LICENSE.txt',
            'Data/en.onnx','Data/korean.onnx','Data/en.txt','Data/korean.txt','Data/songs.json','Data/dlcs.json','Data/NOTICE.txt','Data/PaddleOCR-LICENSE.txt','Data/Velopack-LICENSE.txt',
            'Data/THIRD-PARTY-NOTICES.txt','Data/Intel-IPP-EULA.rtf'
        $private = Get-ChildItem -LiteralPath $folder -File -Force -Recurse | Where-Object {
            $rel = [IO.Path]::GetRelativePath($folder,$_.FullName).Replace('\','/')
            $rel -notin $files -and $rel -notmatch '^(?:[a-zA-Z-]+/)?[^/]+\.dll$' -and $rel -notmatch '^Licenses/microsoft\.[^/]+-(?:license|third-?party-?notices)(?:\.txt)?$'
        }
        if ($private) { throw 'Unexpected local files in publish folder. Move them to a private folder before packaging.' }
    }
    if (!$SkipInstaller) {
        $toolVersion=([xml](Get-Content -Raw -LiteralPath 'src/VTrack.csproj')).Project.ItemGroup.PackageReference |
            Where-Object Include -eq 'Velopack' | Select-Object -ExpandProperty Version
        $toolDir=Join-Path $root ".tools/vpk-$toolVersion"
        $vpk=Join-Path $toolDir 'vpk.exe'
        if (!(Test-Path -LiteralPath $vpk)) {
            dotnet tool install vpk --version $toolVersion --tool-path $toolDir --source https://api.nuget.org/v3/index.json
            if ($LASTEXITCODE) {throw 'Velopack CLI installation failed'}
        }
        $release=Join-Path $root "dist/releases/$version"
        & $vpk pack --runtime win-x64 --packId VTrack.App --packVersion $version --packTitle VTrack --packAuthors mounismoun --mainExe VTrack.exe --icon src/VTrack.ico --packDir $folder --outputDir $release --noPortable --delta None --framework vcredist143-x64
        if ($LASTEXITCODE) {throw 'Installer build failed'}
        Write-Output "Release assets: $release"
    }
    if (!$SkipZip) {
        $target=Join-Path $root "dist/$base.zip"
        if (Test-Path -LiteralPath $target) { $target=Join-Path $root ("dist/$base-"+(Get-Date -Format 'yyyyMMdd-HHmmss')+'.zip') }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [IO.Compression.ZipFile]::CreateFromDirectory($folder,$target,[IO.Compression.CompressionLevel]::Optimal,$true)
        Get-FileHash -LiteralPath $target -Algorithm SHA256 | Format-List
    }
    Write-Output "App: $folder/VTrack.exe"
}
finally { Pop-Location }
