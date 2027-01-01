param(
    [Parameter(Mandatory=$true)][string]$UnityPath,
    [string]$CacheDirectory = (Join-Path $env:TEMP 'vurst-sensing-cache'),
    [string]$SdkPath
)
$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath $UnityPath -PathType Leaf)) { throw 'Unity executable not found.' }
$packagePath = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$cache = [IO.Path]::GetFullPath($CacheDirectory)
New-Item -ItemType Directory -Force $cache | Out-Null
function Get-VerifiedAsset([string]$Name,[string]$Url,[string]$Hash) {
    $file = Join-Path $cache $Name
    if (!(Test-Path -LiteralPath $file)) {
        $partial = "$file.$([guid]::NewGuid()).download"
        Invoke-WebRequest -Uri $Url -OutFile $partial
        if ((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $Hash) { throw "Checksum mismatch: $Name" }
        Move-Item -LiteralPath $partial -Destination $file
    }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $Hash) { throw "Checksum mismatch: $Name" }
    return $file
}
$tar = Get-VerifiedAsset 'com.github.homuler.mediapipe-0.16.3.tgz' 'https://github.com/homuler/MediaPipeUnityPlugin/releases/download/v0.16.3/com.github.homuler.mediapipe-0.16.3.tgz' 'CC3E77A219E0B99618AE3BE64C31A566197DEEDC69C1E136ACF52D65D7CF2E79'
$null = Get-VerifiedAsset 'face_landmarker.task' 'https://storage.googleapis.com/mediapipe-models/face_landmarker/face_landmarker/float16/1/face_landmarker.task' '64184E229B263107BC2B804C6625DB1341FF2BB731874B0BCC2FE6544E0BC9FF'
$null = Get-VerifiedAsset 'hand_landmarker.task' 'https://storage.googleapis.com/mediapipe-models/hand_landmarker/hand_landmarker/float16/1/hand_landmarker.task' 'FBC2A30080C3C557093B5DDFC334698132EB341044CCEE322CCF8BCF3607CDE1'
$null = Get-VerifiedAsset 'pose_landmarker_lite.task' 'https://storage.googleapis.com/mediapipe-models/pose_landmarker/pose_landmarker_lite/float16/1/pose_landmarker_lite.task' '59929E1D1EE95287735DDD833B19CF4AC46D29BC7AFDDBBF6753C459690D574A'
$null = Get-VerifiedAsset 'pose.jpg' 'https://storage.googleapis.com/mediapipe-assets/pose.jpg' 'C8A830ED683C0276D713DD5AEDA28F415F10CD6291972084A40D0D8B934ED62B'
$null = Get-VerifiedAsset 'portrait.jpg' 'https://storage.googleapis.com/mediapipe-assets/portrait.jpg' 'A6F11EFAA834706DB23F275B6115058FA87FC7F14362681E6ABE14E82749DE3E'
$null = Get-VerifiedAsset 'thumb_up.jpg' 'https://storage.googleapis.com/mediapipe-assets/thumb_up.jpg' '5D673C081AB13B8A1812269FF57047066F9C33C07DB5F4178089E8CB3FDC0291'
$project = Join-Path $env:TEMP ('vurst-sensing-validation-' + [guid]::NewGuid().ToString('N'))
foreach($dir in @('Packages','ProjectSettings','Assets\Editor')) { New-Item -Force -ItemType Directory (Join-Path $project $dir) | Out-Null }
$deps = [ordered]@{
    'com.vurst.plugin-sdk' = 'https://github.com/VURST-project/plugin-sdk.git#e8444b114533306cffee1d0fbf15649c1542b4f0'
    'com.vurst.service-sensing' = 'file:' + $packagePath.Replace('\','/')
    'com.github.homuler.mediapipe' = 'file:' + $tar.Replace('\','/')
    'com.unity.ugui' = '2.0.0'
    'com.unity.test-framework' = '1.4.6'
}
if ($SdkPath) { $deps['com.vurst.plugin-sdk'] = 'file:' + (Resolve-Path $SdkPath).Path.Replace('\','/') }
foreach($module in @('imageconversion','assetbundle','unitywebrequest','unitywebrequestassetbundle','unitywebrequesttexture','physics','audio','animation')) { $deps["com.unity.modules.$module"]='1.0.0' }
@{ dependencies=$deps } | ConvertTo-Json -Depth 6 | Set-Content -Encoding UTF8 (Join-Path $project 'Packages/manifest.json')
'm_EditorVersion: 6000.3.6f1' | Set-Content -Encoding ASCII (Join-Path $project 'ProjectSettings/ProjectVersion.txt')
Copy-Item -LiteralPath (Join-Path $packagePath 'Tests~/NativeSmoke/SensingSmoke.cs') -Destination (Join-Path $project 'Assets/Editor/SensingSmoke.cs')
$env:VURST_SENSING_CACHE = $cache
$log = Join-Path $project 'sensing-smoke.log'
$p = Start-Process -FilePath $UnityPath -ArgumentList @('-batchmode','-nographics','-quit','-projectPath',('"' + $project + '"'),'-executeMethod','SensingSmoke.Run','-logFile',('"' + $log + '"')) -PassThru -Wait -WindowStyle Hidden
if($p.ExitCode -ne 0 -or !(Select-String -LiteralPath $log -SimpleMatch 'VURST_SENSING_PASS' -Quiet)) { throw "Native verification failed. See $log" }
Select-String -LiteralPath $log -Pattern 'VURST_SENSING_FIXTURE|VURST_SENSING_BODY|VURST_SENSING_PASS' | ForEach-Object Line
Write-Output "Validation log: $log"
