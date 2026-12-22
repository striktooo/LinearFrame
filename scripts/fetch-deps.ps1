<#
.SYNOPSIS
  Downloads the playback engine (libmpv), ffmpeg and the text recognition engine into ./deps - needed to build and run LinearFrame.

.DESCRIPTION
  * libmpv: latest "mpv-dev-x86_64" build from https://github.com/shinchiro/mpv-winbuild-cmake (the Windows build linked from mpv.io)
  * ffmpeg: a pinned "release essentials" build of https://www.gyan.dev/ffmpeg/builds/ (linked from ffmpeg.org), from its GitHub page
  * .NET: the newest patch of the .NET 10 runtime from Microsoft - the package carries its own copy, and an SDK that was
    installed a while ago would only bring an old one along
  * text recognition: ONNX Runtime (Microsoft's NuGet package, pinned version) and PaddleOCR's models in ONNX form, from
    PaddlePaddle's own pages on Hugging Face (pinned commits), every file checked against a pinned SHA-256 and then packed
    to half the size (scripts/OcrModels.cs); plus the Visual C++ runtime that onnxruntime.dll needs, copied from the local
    Visual Studio "Redist" folder (app-local deployment, so nothing has to be installed on the target PC).
  -UseLocalFfmpeg copies ffmpeg.exe from PATH instead of downloading it (to try things out - build.ps1 never does that).

.EXAMPLE
  pwsh scripts/fetch-deps.ps1
#>
param(
    [switch]$UseLocalFfmpeg,
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$root = Split-Path -Parent $PSScriptRoot
$deps = Join-Path $root 'deps'
$mpvDir = Join-Path $deps 'mpv'
$ffDir = Join-Path $deps 'ffmpeg'
$ocrDir = Join-Path $deps 'ocr'
$dl = Join-Path $deps 'download'
New-Item -ItemType Directory -Force $deps, $mpvDir, $ffDir, $ocrDir, $dl | Out-Null

function Expand-7z([string]$archive, [string]$dest) {
    $sevenZip = Get-Command 7z -ErrorAction SilentlyContinue
    if ($sevenZip) { & $sevenZip.Source x -y "-o$dest" $archive | Out-Null }
    else { & "$env:SystemRoot\System32\tar.exe" -xf $archive -C $dest }   # Windows' bsdtar reads .7z too
    if ($LASTEXITCODE -ne 0) { throw "Could not extract $archive" }
}

function Test-Sha256([string]$path, [string]$sha) {
    (Test-Path $path) -and ((Get-FileHash $path -Algorithm SHA256).Hash -eq $sha.ToUpperInvariant())
}

# ---------------------------------------------------------------- libmpv
$libmpv = Join-Path $mpvDir 'libmpv-2.dll'
if ($Force -or -not (Test-Path $libmpv)) {
    Write-Host 'Looking up the latest libmpv build...'
    $headers = @{ 'User-Agent' = 'LinearFrame-build' }
    if ($env:GITHUB_TOKEN) { $headers['Authorization'] = "Bearer $env:GITHUB_TOKEN" }
    $rel = Invoke-RestMethod -Headers $headers 'https://api.github.com/repos/shinchiro/mpv-winbuild-cmake/releases/latest'
    $asset = $rel.assets | Where-Object { $_.name -match '^mpv-dev-x86_64-\d{8}-git-[0-9a-f]+\.7z$' } | Select-Object -First 1
    if (-not $asset) { throw 'mpv-dev-x86_64 asset not found in the latest release' }
    $file = Join-Path $dl $asset.name
    Write-Host "Downloading $($asset.name) ($([math]::Round($asset.size / 1MB, 1)) MB)"
    Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $file -Headers @{ 'User-Agent' = 'LinearFrame-build' }
    if ($asset.digest -and $asset.digest -ne "sha256:$((Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant())") { throw "$($asset.name) is not the file GitHub lists (checksum)" }
    Expand-7z $file $mpvDir
    if (-not (Test-Path $libmpv)) { throw 'libmpv-2.dll missing after extraction' }
    Set-Content (Join-Path $mpvDir 'VERSION.txt') $asset.name
}
Write-Host "libmpv: $libmpv"

# ---------------------------------------------------------------- ffmpeg
# Its decoders read files from anywhere, and holes in them are found all the time (https://ffmpeg.org/security.html): look for
# a newer release before every release of LinearFrame - build.ps1 says so when there is one.
$ffBuild = 'ffmpeg-9.1-essentials_build'
$ffSha = '835b9a733445ba7a56a37a26cf7bde84e2f3ce7da2a8ec984276bb2abb1b922c' # of the .7z
$ffmpeg = Join-Path $ffDir 'ffmpeg.exe'
$ffNote = Join-Path $ffDir 'VERSION.txt'
$local = if ($UseLocalFfmpeg) { Get-Command ffmpeg -ErrorAction SilentlyContinue }
if ($local) {
    Copy-Item $local.Source $ffmpeg
    Set-Content $ffNote "copied from $($local.Source)"
}
elseif ($Force -or -not (Test-Path $ffmpeg) -or -not (Test-Path $ffNote) -or (Get-Content $ffNote -Raw).Trim() -ne $ffBuild) {
    $file = Join-Path $dl "$ffBuild.7z"
    if (-not (Test-Sha256 $file $ffSha)) {
        Write-Host "Downloading $ffBuild.7z (37 MB)"
        Invoke-WebRequest -Uri "https://github.com/GyanD/codexffmpeg/releases/download/$($ffBuild.Split('-')[1])/$ffBuild.7z" -OutFile $file
        if (-not (Test-Sha256 $file $ffSha)) { Remove-Item $file; throw "$ffBuild.7z does not match the pinned SHA-256" }
    }
    $tmp = Join-Path $dl 'ffmpeg-extract'
    if (Test-Path $tmp) { Remove-Item -Recurse -Force $tmp }
    New-Item -ItemType Directory -Force $tmp | Out-Null
    Expand-7z $file $tmp
    $exe = Get-ChildItem -Recurse -Path $tmp -Filter ffmpeg.exe | Select-Object -First 1
    if (-not $exe) { throw 'ffmpeg.exe not found in the archive' }
    Copy-Item $exe.FullName $ffmpeg
    Set-Content $ffNote $ffBuild
    Remove-Item -Recurse -Force $tmp
}
Write-Host "ffmpeg: $ffmpeg ($((Get-Content $ffNote -Raw).Trim()))"

# ---------------------------------------------------------------- .NET
# Its patches come about once a month and close holes; Microsoft's list of releases names the newest one, its archives and
# their checksums.
$netDir = Join-Path $deps 'dotnet'
$netList = Join-Path $dl 'dotnet-10.0-releases.json'
try { Invoke-WebRequest -Uri 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json' -OutFile $netList }
catch { if (-not (Test-Path $netList)) { throw }; Write-Warning "The list of .NET releases can't be reached - the one from $((Get-Item $netList).LastWriteTime.ToString('yyyy-MM-dd')) counts" }
$net = Get-Content $netList -Raw | ConvertFrom-Json
$net = $net.releases | Where-Object { $_.'release-version' -eq $net.'latest-release' } | Select-Object -First 1
$netVersion = $net.runtime.version
if ($Force -or -not (Test-Path (Join-Path $netDir "complete-$netVersion.txt"))) {
    if (Test-Path $netDir) { Remove-Item -Recurse -Force $netDir }
    New-Item -ItemType Directory -Force $netDir | Out-Null
    foreach ($part in @(@($net.runtime, 'dotnet-runtime-win-x64.zip'), @($net.windowsdesktop, 'windowsdesktop-runtime-win-x64.zip'))) {
        $entry = $part[0].files | Where-Object { $_.name -eq $part[1] } | Select-Object -First 1
        if (-not $entry -or $entry.url -notlike 'https://builds.dotnet.microsoft.com/*') { throw "$($part[1]) $netVersion is not in Microsoft's list" }
        $file = Join-Path $dl (Split-Path -Leaf $entry.url)
        if (-not (Test-Path $file) -or (Get-FileHash $file -Algorithm SHA512).Hash -ne $entry.hash) {
            Write-Host "Downloading $(Split-Path -Leaf $file) (Microsoft, about 40 MB)"
            Invoke-WebRequest -Uri $entry.url -OutFile $file
            if ((Get-FileHash $file -Algorithm SHA512).Hash -ne $entry.hash) { Remove-Item $file; throw "$(Split-Path -Leaf $file) does not match the SHA-512 in Microsoft's list" }
        }
        Expand-Archive -Path $file -DestinationPath $netDir -Force
    }
    foreach ($needed in "host/fxr/$netVersion/hostfxr.dll", "shared/Microsoft.NETCore.App/$netVersion/coreclr.dll", "shared/Microsoft.WindowsDesktop.App/$netVersion/PresentationFramework.dll") {
        if (-not (Test-Path (Join-Path $netDir $needed))) { throw "$needed missing after extraction" }
    }
    Set-Content (Join-Path $netDir "complete-$netVersion.txt") "Microsoft .NET $netVersion, released $($net.'release-date')"
}
Write-Host ".NET: $netVersion ($($net.'release-date'))"

# ---------------------------------------------------------------- text recognition (ONNX Runtime + PP-OCRv6 / v5)
$ortVersion = '1.32.0'
$ortDll = Join-Path $ocrDir 'onnxruntime.dll'
$ortSha = '348C3D29D6995EEE37E3451825EADDB7EA7400BE3AFDA6CA2286B12BC775F042'
if ($Force -or -not (Test-Sha256 $ortDll $ortSha)) {
    $pkg = Join-Path $dl "microsoft.ml.onnxruntime.$ortVersion.nupkg"
    if (-not (Test-Path $pkg)) {
        Write-Host "Downloading ONNX Runtime $ortVersion (NuGet package, ~180 MB, once)"
        Invoke-WebRequest -Uri "https://api.nuget.org/v3-flatcontainer/microsoft.ml.onnxruntime/$ortVersion/microsoft.ml.onnxruntime.$ortVersion.nupkg" -OutFile $pkg
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead($pkg)
    try {
        foreach ($pair in @(
                @('runtimes/win-x64/native/onnxruntime.dll', 'onnxruntime.dll'),
                @('LICENSE', 'onnxruntime-LICENSE.txt'),
                @('ThirdPartyNotices.txt', 'onnxruntime-ThirdPartyNotices.txt'))) {
            $entry = $zip.GetEntry($pair[0])
            if (-not $entry) { throw "$($pair[0]) missing in the ONNX Runtime package" }
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $ocrDir $pair[1]), $true)
        }
    }
    finally { $zip.Dispose() }
    if (-not (Test-Sha256 $ortDll $ortSha)) { throw 'onnxruntime.dll does not match the pinned SHA-256' }
}

# PaddleOCR's models (PaddlePaddle, Apache 2.0): the detector, two recognisers for Latin letters, Chinese and Japanese - a
# quick one and a thorough one - and one for each of the other scripts. "Onnx" and "Yml" are the downloads, "Packed" is what
# scripts/OcrModels.cs makes of the model: the same weights as 16-bit numbers (half the size, the same readings). The
# letters a recogniser knows come out of its .yml.
$models = @(
    @{ Name = 'PP-OCRv6_tiny_det'; Commit = '2ba1506c0380b8f0b03dd142459aac66d4421f6c'
       Onnx = '193bab7a04fca699a6c82e6abb5b81bdb28177f0abd4062552b04908dafb19f8'; Packed = 'eac9368d1c9ca84b0b10fd72b1f2e1f514af7bacd173a847301c074127ad3529' },
    @{ Name = 'PP-OCRv6_tiny_rec'; Commit = '2612ab37152ae0a677521bae4e1e3d4fb4cf7c30'
       Onnx = '9ef676d6ed3c88256a2d92c640c44f25b0c40947e111b14b8be8f594091563e6'; Yml = '66170210bad538e83fff3c4a3867e547d6bf20b50d64b20347c4b913f3034ea1'; Packed = '4bed57a28cbaecdb0177d647cdf0722dce283d8def6214c69d19e3ad06a19fff' },
    @{ Name = 'PP-OCRv6_small_rec'; Commit = 'b8f84f0b80c529de40b4fbb3544b84fa7233a513'
       Onnx = '5435fd747c9e0efe15a96d0b378d5bd157e9492ed8fd80edf08f30d02fa24634'; Yml = 'ab078671bb49f06228eadccd34f1bb501e157f7a047095ffb943ba81512c77d1'; Packed = '5a6c5398c9ec67910f8e65b8fe31e18c2b660bd1214ef1dc7f281b57f54950e8' },
    @{ Name = 'cyrillic_PP-OCRv5_mobile_rec'; Commit = '2cef88145434beb8afa9dd82d77d799eb1ad7b29'
       Onnx = '5371ee1ddaa7983cc62d0818d99e982b6804638c85e4f960d59a574094e172e5'; Yml = '5c76cc91fa98410178a09f498db10050d0ec1634a660053d3005ab7be581f501'; Packed = '8f88fc4aed4fb30253121a60fc8d89044acc4c386eec6af64b36352b940fa843' },
    @{ Name = 'arabic_PP-OCRv5_mobile_rec'; Commit = '14aaedcd75825982689ecf5cd64ab33ee083215a'
       Onnx = '799113ebf267fbe742deb99eb36e8d42c9ddc5291ceacf92add41b4d52a59110'; Yml = '21368419e6c016c31db55d316d59e11c128e1913e6e6fe10287084710043d3a6'; Packed = '3aae2ba733cc845e2752f883032563c8cddfc1e0c3a78eae454dc9797c696566' },
    @{ Name = 'el_PP-OCRv5_mobile_rec'; Commit = '8152b89d2ee0e1d4c92decab75fe75e5e3d836b6'
       Onnx = '2acf17fcaea2bc81b878e311e6263b8885f48bb03796f75f9f30ed3242bbaa6d'; Yml = '17d85b2fe2d2f24cd4ab07bcbc33e0c126859b956ced36e281dc65e2d0c1f0bf'; Packed = '72a1efcc3e1b9564b9193f5b3254491a7c381998de3ceb1bc775b4a6e8e87712' },
    @{ Name = 'korean_PP-OCRv5_mobile_rec'; Commit = '5c6f574b8e2230adf4287b33e736d71b9fabd28e'
       Onnx = '92f0b7785e64fc9090106a241cf4c1eb97472824558272751b88a2a4476d3a08'; Yml = 'f757fa1c40e99edcf27e9cce879b93eb2a51fa46f5ef39095689b8c37dd75998'; Packed = 'e0250023dc2f2270e547190d23735db2adcf0abe9ab85babc25739994ede3752' },
    @{ Name = 'th_PP-OCRv5_mobile_rec'; Commit = '1d4adbbafb1034a2fd6618498575b81ea7b69f69'
       Onnx = '27618be66018f8598ac0a526a593f9f1cebf794e7eded93428e8fb016e537f5f'; Yml = 'f6ba7fefc38ca1ff398ddafa75d67d16e0b3757c4e6c833adffee98a981766c9'; Packed = '01ba182a250bdad9d311d7b04a5077dcb44fc1c03ac994b52605e60420ac122d' },
    @{ Name = 'devanagari_PP-OCRv5_mobile_rec'; Commit = '251aec19e36739540d35e2cc943f6aa7503b98e5'
       Onnx = 'cb789212ce96c69d3e74728ae4309d179281d68cb3945d0616b67cafab41c986'; Yml = '9bd172dd26440c8ce94d1cde5d5baea6aefdc7cf3c5c8492e0beedef656d4e54'; Packed = 'c12c2676f7b264205bcc6baf37c6a2e8307e422ddb4216cad8ee754641aaf7d4' },
    @{ Name = 'ta_PP-OCRv5_mobile_rec'; Commit = '0db89798af0d5218fad9ea7ace0557526e9077f1'
       Onnx = 'c6d2b682d2a0ea4cb1fccdba295976f93fd439964d16cdc666cadef531accbee'; Yml = '88a28f5a1bb30cabe38a0985cb5e6619fa4f0c7c78e57a08274674228c5219a6'; Packed = 'b4335415235a563d5baf0ce9bb9f92b0e770954704ae2e4d082114f2a7691724' },
    @{ Name = 'te_PP-OCRv5_mobile_rec'; Commit = 'f1197c83430241c58c64b0952b3a80366d04eeba'
       Onnx = '8238bfc46d4cffe720ed6706e3842802467343497428693ff2bfb4e6b3caa36b'; Yml = 'acebbe53f1831bf28ddfed75aedf58225d7aa5d09100c1d5a9140a2a53b137ce'; Packed = '8b0813de7f41081914bd7a394638024248268903568030feecda4a87038d7692' }
)
$modelDl = Join-Path $dl 'ocr'
New-Item -ItemType Directory -Force $modelDl | Out-Null
foreach ($m in $models) {
    $packed = Join-Path $ocrDir "$($m.Name).onnx"
    $letters = Join-Path $ocrDir "$($m.Name).txt"
    if (-not $Force -and (Test-Sha256 $packed $m.Packed) -and (-not $m.Yml -or (Test-Path $letters))) { continue }
    foreach ($part in @(@('onnx', $m.Onnx), @('yml', $m.Yml))) {
        if (-not $part[1]) { continue }
        $file = Join-Path $modelDl "$($m.Name).$($part[0])"
        if (Test-Sha256 $file $part[1]) { continue }
        Write-Host "Downloading $($m.Name).$($part[0])"
        Invoke-WebRequest -Uri "https://huggingface.co/PaddlePaddle/$($m.Name)_onnx/resolve/$($m.Commit)/inference.$($part[0])" -OutFile $file
        if (-not (Test-Sha256 $file $part[1])) { Remove-Item $file; throw "$($m.Name).$($part[0]) does not match the pinned SHA-256" }
    }
    if (-not ('OcrModels' -as [type])) { Add-Type -Path (Join-Path $PSScriptRoot 'OcrModels.cs') }
    [OcrModels]::Halve((Join-Path $modelDl "$($m.Name).onnx"), $packed)
    if ($m.Yml) { [void][OcrModels]::Dictionary((Join-Path $modelDl "$($m.Name).yml"), $letters) }
    if (-not (Test-Sha256 $packed $m.Packed)) { throw "$($m.Name).onnx did not come out of the packing as expected" }
}
# the models of earlier versions (1.2 and 1.3) are not shipped any more
foreach ($old in 'ch_PP-OCRv5_det_mobile.onnx', 'latin_PP-OCRv5_rec_mobile.onnx', 'ppocrv5_latin_dict.txt') {
    $file = Join-Path $ocrDir $old
    if (Test-Path $file) { Remove-Item $file }
}

# onnxruntime.dll is built with Visual C++: its runtime goes next to it (Microsoft's app-local deployment), from the
# newest Visual Studio "Redist" folder on this PC - so a PC without the VC++ Redistributable reads text too
$vcFiles = 'vcruntime140.dll', 'vcruntime140_1.dll', 'msvcp140.dll', 'msvcp140_1.dll'
if ($Force -or ($vcFiles | Where-Object { -not (Test-Path (Join-Path $ocrDir $_)) })) {
    $crt = Get-ChildItem -Path "$env:ProgramFiles\Microsoft Visual Studio", "${env:ProgramFiles(x86)}\Microsoft Visual Studio" -Recurse -Directory -Filter 'Microsoft.VC14*.CRT' -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -match '\\Redist\\MSVC\\[\d.]+\\x64\\' } |
        Sort-Object { [version](($_.FullName -replace '.*\\MSVC\\([\d.]+)\\.*', '$1')) } -Descending | Select-Object -First 1
    if ($crt) {
        foreach ($f in $vcFiles) { Copy-Item (Join-Path $crt.FullName $f) $ocrDir }
        Write-Host "Visual C++ runtime: $($crt.FullName)"
    }
    else {
        Write-Warning 'No Visual Studio "Redist" folder found - copying the Visual C++ runtime installed in Windows'
        foreach ($f in $vcFiles) { Copy-Item (Join-Path "$env:SystemRoot\System32" $f) $ocrDir }
    }
}
Write-Host "text recognition: $ocrDir"
