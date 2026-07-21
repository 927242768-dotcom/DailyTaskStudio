$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$Repo = Split-Path -Parent $Root
$SourceApp = Join-Path $Root "app\src\main"
$WorkRoot = Join-Path $env:TEMP "DailyTaskStudioAndroidBuild"
$App = Join-Path $WorkRoot "app\src\main"
$Build = Join-Path $WorkRoot "build"
$Dist = Join-Path $Repo "dist\Android"
$ApkName = "DailyTaskStudio-Android.apk"

$AndroidHome = $env:ANDROID_HOME
if ([string]::IsNullOrWhiteSpace($AndroidHome)) {
    $AndroidHome = Join-Path $Repo "tools\android-sdk"
}

$BuildAndroidHome = Join-Path $WorkRoot "android-sdk"
$TempRoot = [System.IO.Path]::GetFullPath($env:TEMP)
$WorkRootFull = [System.IO.Path]::GetFullPath($WorkRoot)
if (!$WorkRootFull.StartsWith($TempRoot, [StringComparison]::OrdinalIgnoreCase)) {
    throw "Refusing to use temp build root outside TEMP: $WorkRootFull"
}

Remove-Item -Recurse -Force $WorkRoot -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $App, $BuildAndroidHome, $Dist | Out-Null
Copy-Item -Recurse -Force (Join-Path $SourceApp "*") $App
Copy-Item -Recurse -Force (Join-Path $AndroidHome "build-tools") $BuildAndroidHome
Copy-Item -Recurse -Force (Join-Path $AndroidHome "platforms") $BuildAndroidHome

$Aapt2 = Get-ChildItem -Path (Join-Path $BuildAndroidHome "build-tools") -Recurse -Filter "aapt2.exe" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending |
    Select-Object -First 1
$D8 = Get-ChildItem -Path (Join-Path $BuildAndroidHome "build-tools") -Recurse -Filter "d8.bat" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending |
    Select-Object -First 1
$ApkSigner = Get-ChildItem -Path (Join-Path $BuildAndroidHome "build-tools") -Recurse -Filter "apksigner.bat" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending |
    Select-Object -First 1
$ZipAlign = Get-ChildItem -Path (Join-Path $BuildAndroidHome "build-tools") -Recurse -Filter "zipalign.exe" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending |
    Select-Object -First 1
$AndroidJar = Get-ChildItem -Path (Join-Path $BuildAndroidHome "platforms") -Recurse -Filter "android.jar" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending |
    Select-Object -First 1

function Find-JavaTool([string]$name) {
    $fromPath = Get-Command $name -ErrorAction SilentlyContinue
    if ($fromPath) {
        return $fromPath.Source
    }

    $candidates = @(
        $(if (![string]::IsNullOrWhiteSpace($env:JAVA_HOME)) { Join-Path $env:JAVA_HOME "bin\$name" }),
        "E:\Java\bin\$name",
        "C:\Program Files\Java\jdk-17\bin\$name",
        "C:\Program Files\Java\jdk-21\bin\$name"
    )

    foreach ($candidate in $candidates) {
        if (![string]::IsNullOrWhiteSpace($candidate) -and (Test-Path $candidate)) {
            return $candidate
        }
    }

    return $null
}

$JavacTool = Find-JavaTool "javac.exe"
$JarTool = Find-JavaTool "jar.exe"
$KeyTool = Find-JavaTool "keytool.exe"

if (!$Aapt2 -or !$D8 -or !$ApkSigner -or !$ZipAlign -or !$AndroidJar) {
    throw "Android SDK is incomplete. Missing aapt2, d8, apksigner, zipalign, or android.jar. SDK: $AndroidHome"
}

if (!$JavacTool -or !$JarTool -or !$KeyTool) {
    throw "JDK is incomplete. Missing javac.exe, jar.exe, or keytool.exe."
}

function Run-Checked([string]$exe, [string[]]$arguments) {
    & $exe @arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed ($LASTEXITCODE): $exe $($arguments -join ' ')"
    }
}

Remove-Item -Recurse -Force $Build -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force $Build, $Dist | Out-Null
New-Item -ItemType Directory -Force (Join-Path $Build "compiled"), (Join-Path $Build "gen"), (Join-Path $Build "classes"), (Join-Path $Build "dex") | Out-Null

Run-Checked $Aapt2.FullName @("compile", "--dir", (Join-Path $App "res"), "-o", (Join-Path $Build "compiled\resources.zip"))
Run-Checked $Aapt2.FullName @(
    "link",
    "-o", (Join-Path $Build "unsigned.apk"),
    "-I", $AndroidJar.FullName,
    "--manifest", (Join-Path $App "AndroidManifest.xml"),
    "-R", (Join-Path $Build "compiled\resources.zip"),
    "--java", (Join-Path $Build "gen"),
    "--min-sdk-version", "23",
    "--target-sdk-version", "35",
    "--version-code", "27",
    "--version-name", "1.1.27",
    "--auto-add-overlay"
)

$JavaSources = @(
    Get-ChildItem -Recurse -Filter "*.java" (Join-Path $App "java")
    Get-ChildItem -Recurse -Filter "*.java" (Join-Path $Build "gen")
) | ForEach-Object { $_.FullName }

$GeneratedPath = Join-Path $Build "gen"
$JavacArgs = @("-encoding", "UTF-8", "-source", "1.8", "-target", "1.8", "-classpath", "$($AndroidJar.FullName);$GeneratedPath", "-d", (Join-Path $Build "classes")) + $JavaSources
Run-Checked $JavacTool $JavacArgs

$ClassFiles = Get-ChildItem -Recurse -Filter "*.class" (Join-Path $Build "classes") | ForEach-Object { $_.FullName }
$D8Args = @("--lib", $AndroidJar.FullName, "--output", (Join-Path $Build "dex")) + $ClassFiles
Run-Checked $D8.FullName $D8Args

Push-Location (Join-Path $Build "dex")
Run-Checked $JarTool @("uf", (Join-Path $Build "unsigned.apk"), "classes.dex")
Pop-Location

$Aligned = Join-Path $Build "aligned.apk"
Run-Checked $ZipAlign.FullName @("-f", "-p", "4", (Join-Path $Build "unsigned.apk"), $Aligned)

$StableKeyStore = Join-Path $Root "dailytaskstudio-debug.keystore"
$KeyStore = Join-Path $WorkRoot "dailytaskstudio-debug.keystore"
if (Test-Path $StableKeyStore) {
    Copy-Item -Force $StableKeyStore $KeyStore
}

if (!(Test-Path $KeyStore)) {
    Run-Checked $KeyTool @(
        "-genkeypair", "-v",
        "-keystore", $KeyStore,
        "-storepass", "DailyTaskStudio123",
        "-keypass", "DailyTaskStudio123",
        "-alias", "dailytaskstudio",
        "-keyalg", "RSA",
        "-keysize", "2048",
        "-validity", "10000",
        "-dname", "CN=DailyTaskStudio, OU=DailyTaskStudio, O=DailyTaskStudio, L=Chengdu, ST=Sichuan, C=CN"
    )
    Copy-Item -Force $KeyStore $StableKeyStore
}

$BuildOutput = Join-Path $WorkRoot $ApkName
Run-Checked $ApkSigner.FullName @(
    "sign",
    "--ks", $KeyStore,
    "--ks-key-alias", "dailytaskstudio",
    "--ks-pass", "pass:DailyTaskStudio123",
    "--key-pass", "pass:DailyTaskStudio123",
    "--out", $BuildOutput,
    $Aligned
)

Run-Checked $ApkSigner.FullName @("verify", "--verbose", $BuildOutput)

$Output = Join-Path $Dist $ApkName
Copy-Item -Force $BuildOutput $Output
Write-Host "APK generated: $Output"
