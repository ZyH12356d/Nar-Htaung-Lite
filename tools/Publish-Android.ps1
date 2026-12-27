# Run with -CheckOnly to build and verify without exporting a release.
[CmdletBinding()]
param([switch]$CheckOnly)

$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$project = Join-Path $root 'MusicPlayer\MusicPlayer.csproj'
$vault = Join-Path $HOME 'Nar-Htaung-Lite-Signing-Vault\v1-original.keystore'
$fingerprint = '58a843e7950eec2e3ed19d5633597b6af5c76e06cd89eb09433338ba6b4f82eb'
$package = 'com.companyname.musicplayer'
$output = Join-Path $root 'artifacts\releases\v1-compatible'
$previous = 5 # Highest known v1 versionCode, including 1.2.2
foreach ($file in Get-ChildItem -LiteralPath $output -Filter '*.apk' -ErrorAction SilentlyContinue) {
    if ($file.Name -match '-code(\d+)\.apk$') {
        $previous = [Math]::Max($previous, [int]$Matches[1])
    }
}
[xml]$xml = Get-Content -LiteralPath $project -Raw
$settings = @($xml.Project.PropertyGroup | Where-Object { $_.ApplicationVersion })
if ($settings.Count -ne 1) { throw 'Expected one ApplicationVersion in MusicPlayer.csproj.' }
$code = [int]$settings[0].ApplicationVersion
$version = [string]$settings[0].ApplicationDisplayVersion
if ($version -notmatch '^[0-9][0-9A-Za-z._+-]*$') { throw 'Invalid display version for APK filename.' }
if ($code -le $previous) {
    $message = "ApplicationVersion is $code. Choose a code above $previous and all distributed builds in MusicPlayer.csproj."
    if (!$CheckOnly) { throw $message }
    Write-Warning $message
}
if (!(Test-Path -LiteralPath $vault -PathType Leaf)) { throw "Missing recovered keystore at $vault" }
$sdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, 'C:\Program Files (x86)\Android\android-sdk') |
    Where-Object { $_ -and (Test-Path "$_\build-tools") } | Select-Object -First 1
if (!$sdk) { throw 'Set ANDROID_HOME to the Android SDK directory.' }
$build = Get-ChildItem "$sdk\build-tools" -Directory |
    Where-Object { $_.Name -match '^\d+\.\d+\.\d+$' -and (Test-Path "$($_.FullName)\apksigner.bat") -and (Test-Path "$($_.FullName)\aapt.exe") } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$build) { throw 'Install Android SDK Build Tools with apksigner and aapt.' }

$stage = Join-Path $root "artifacts\android-check-$([guid]::NewGuid())"
New-Item -ItemType Directory -Path $stage | Out-Null
try {
    $previousPassword = $env:NHL_V1_PASSWORD
    $promptedPassword = $null
    try {
        if ([string]::IsNullOrEmpty($previousPassword)) {
            $promptedPassword = Read-Host 'Android v1 signing password' -AsSecureString
            if ($null -eq $promptedPassword -or $promptedPassword.Length -eq 0) {
                throw 'A signing password is required to publish.'
            }
            $env:NHL_V1_PASSWORD = [System.Net.NetworkCredential]::new('', $promptedPassword).Password
        }
        dotnet publish $project -f net10.0-android -c Release -o $stage -p:AndroidPackageFormats=apk `
            -p:AndroidKeyStore=true "-p:AndroidSigningKeyStore=$vault" -p:AndroidSigningKeyAlias=androiddebugkey `
            -p:AndroidSigningStorePass=env:NHL_V1_PASSWORD -p:AndroidSigningKeyPass=env:NHL_V1_PASSWORD
        if ($LASTEXITCODE) { throw "Android publish failed with exit code $LASTEXITCODE." }
    } finally {
        if ($null -ne $promptedPassword) {
            $env:NHL_V1_PASSWORD = $previousPassword
            $promptedPassword.Dispose()
        }
    }
    $apk = Join-Path $stage "$package-Signed.apk"
    if (!(Test-Path -LiteralPath $apk)) { throw "Expected signed APK missing from $stage" }
    $result = & "$($build.FullName)\apksigner.bat" verify --print-certs $apk
    if ($LASTEXITCODE) { throw 'APK signature verification failed.' }
    $signers = @($result | Where-Object { $_ -match '^Signer #\d+ certificate SHA-256 digest:' })
    if ($signers.Count -ne 1 -or $signers[0].Trim() -ne "Signer #1 certificate SHA-256 digest: $fingerprint") {
        throw 'APK signer does not match the original v1 certificate.'
    }
    $manifest = & "$($build.FullName)\aapt.exe" dump badging $apk
    if ($LASTEXITCODE -or !$manifest[0].StartsWith("package: name='$package' versionCode='$code' versionName='$version' ")) {
        throw 'APK package or version differs from the expected release.'
    }
    Write-Host "Verified $package $version (code $code) with v1 SHA-256 $fingerprint"
    if ($CheckOnly) { Write-Host 'Check only. No release exported.'; return }
    [IO.Directory]::CreateDirectory($output) | Out-Null
    $target = Join-Path $output "Nar-Htaung-Lite-$version-code$code.apk"
    [IO.File]::Move($apk, $target)
    Write-Host "Verified release saved to $target"
} finally {
    Remove-Item -LiteralPath $stage -Recurse -Force
}
