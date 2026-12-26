[CmdletBinding()]
param(
  [string]$Version,
  [string]$DevTag = '',
  [string]$OutputPath = '',
  [string]$DesktopCopyDir = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ([string]::IsNullOrWhiteSpace($Version)) {
  $Version = (Get-Content -LiteralPath (Join-Path $repoRoot 'VERSION') -Raw).Trim()
}
if ([string]::IsNullOrWhiteSpace($Version)) {
  throw 'Unable to determine version from VERSION file.'
}

$exeSource = Join-Path $repoRoot 'src-tauri\target\release\local-media-manager.exe'
$bridgeSource = Join-Path $repoRoot 'src-tauri\resources\bridge'
if (-not (Test-Path -LiteralPath $exeSource -PathType Leaf)) {
  throw "Missing compiled Tauri release binary: $exeSource"
}
if (-not (Test-Path -LiteralPath (Join-Path $bridgeSource 'LocalMediaManager.Bridge.exe') -PathType Leaf)) {
  throw "Missing published Bridge binary under: $bridgeSource"
}
if (-not (Test-Path -LiteralPath (Join-Path $bridgeSource 'migrations\0001_InitialSchema.sql') -PathType Leaf)) {
  throw "Missing bundled migration SQL under: $bridgeSource\migrations"
}

$outputRoot = Join-Path $repoRoot 'artifacts\fnos-release'
New-Item -ItemType Directory -Path $outputRoot -Force | Out-Null

$versionLabel = if ([string]::IsNullOrWhiteSpace($DevTag)) { $Version } else { "${Version}_${DevTag}" }
if ([string]::IsNullOrWhiteSpace($OutputPath)) {
  $OutputPath = Join-Path $outputRoot ("Local Media Manager_{0}_x64-portable.zip" -f $versionLabel)
}
$outputParent = Split-Path -Parent $OutputPath
if (-not [string]::IsNullOrWhiteSpace($outputParent)) {
  New-Item -ItemType Directory -Path $outputParent -Force | Out-Null
}

$stageRoot = Join-Path ([IO.Path]::GetTempPath()) ("lmm-portable-stage-" + [Guid]::NewGuid().ToString('N'))
$folderName = "Local Media Manager_$versionLabel-Portable"
$bundleDir = Join-Path $stageRoot $folderName

try {
  New-Item -ItemType Directory -Path (Join-Path $bundleDir 'resources\bridge') -Force | Out-Null

  Copy-Item -LiteralPath $exeSource -Destination (Join-Path $bundleDir 'Local Media Manager.exe') -Force

  # Copy Bridge runtime while excluding debug/extraneous files
  Get-ChildItem -LiteralPath $bridgeSource -Recurse | ForEach-Object {
    $rel = $_.FullName.Substring($bridgeSource.Length).TrimStart('\', '/')
    if ($_.PSIsContainer) {
      New-Item -ItemType Directory -Path (Join-Path (Join-Path $bundleDir 'resources\bridge') $rel) -Force | Out-Null
    } else {
      if ($_.Extension -in '.pdb', '.lib' -or $_.Name -ieq 'web.config' -or $_.Name -ieq 'LocalMediaManager.Migration.exe') {
        return
      }
      $destFile = Join-Path (Join-Path $bundleDir 'resources\bridge') $rel
      $destParent = Split-Path -Parent $destFile
      if (-not (Test-Path -LiteralPath $destParent)) {
        New-Item -ItemType Directory -Path $destParent -Force | Out-Null
      }
      Copy-Item -LiteralPath $_.FullName -Destination $destFile -Force
    }
  }

  $flagContent = @(
    '# Local Media Manager Portable Mode Marker'
    '# 保留此文件即启用绿色免安装便携模式：'
    '# 所有数据库、封面图片、配置、日志、临时缓存与 WebView2 浏览器数据均保存在同级 portable-data 目录内，'
    '# 不会写入系统开始菜单、注册表或 C:\Users\<用户名>\AppData\Local。'
    "version=$versionLabel"
  ) -join "`r`n"
  [IO.File]::WriteAllText((Join-Path $bundleDir 'portable.flag'), $flagContent + "`r`n", [Text.UTF8Encoding]::new($false))

  $readmeContent = @(
    "Local Media Manager $versionLabel - Windows 绿色免安装便携版"
    '============================================================'
    ''
    '1. 首次使用：'
    '   - 请将整个文件夹解压到非系统保护目录（例如 D:\工具\LocalMediaManager 或移动硬盘 / 加密盘），'
    '     不要解压到 C:\Program Files 或压缩包内直接双击运行。'
    '   - 双击「Local Media Manager.exe」即可启动，无需安装，不写注册表，不进开始菜单，'
    '     也不会出现在 Windows「已安装的应用」列表中。'
    ''
    '2. 数据与隐私：'
    '   - 数据库、海报/封面、配置、日志、临时转码缓存与 WebView2 浏览器缓存全部保存在同级'
    '     「portable-data」文件夹中，不会向 C 盘 AppData 留痕。'
    '   - 拔掉移动硬盘或直接删除整个文件夹即可完全无痕清理；拷贝整个文件夹到另一台电脑即可带着全部数据继续使用。'
    ''
    '3. 版本升级（绿色覆盖）：'
    '   - 退出正在运行的程序；'
    '   - 下载新版便携版 .zip，解压后覆盖「Local Media Manager.exe」与「resources」目录，'
    '     保留原有的「portable-data」与「portable.flag」即可无缝升级，数据零丢失。'
    ''
    '4. 运行前提：'
    '   - Windows 10 / 11 (x64) 自带 WebView2 运行时；若首次启动提示缺少 VC++ 运行库，'
    '     按弹窗提示安装微软官方 vc_redist.x64.exe 即可。'
  ) -join "`r`n"
  [IO.File]::WriteAllText((Join-Path $bundleDir '使用说明-绿色便携版.txt'), $readmeContent + "`r`n", [Text.UTF8Encoding]::new($false))

  if (Test-Path -LiteralPath $OutputPath) {
    Remove-Item -LiteralPath $OutputPath -Force
  }

  Add-Type -AssemblyName System.IO.Compression.FileSystem
  [System.IO.Compression.ZipFile]::CreateFromDirectory(
    $stageRoot,
    $OutputPath,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false
  )

  # Verify zip integrity and required entries
  $zip = [System.IO.Compression.ZipFile]::OpenRead($OutputPath)
  try {
    $names = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
    $required = @(
      "$folderName/Local Media Manager.exe",
      "$folderName/portable.flag",
      "$folderName/resources/bridge/LocalMediaManager.Bridge.exe",
      "$folderName/resources/bridge/migrations/0001_InitialSchema.sql"
    )
    foreach ($req in $required) {
      if ($names -notcontains $req) {
        throw "Portable zip missing required entry: $req"
      }
    }
    $entryCount = $names.Count
  } finally {
    $zip.Dispose()
  }

  $item = Get-Item -LiteralPath $OutputPath
  $sha256 = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
  Write-Output ("PORTABLE_ZIP=PASS path={0} bytes={1} entries={2} sha256={3}" -f $item.FullName, $item.Length, $entryCount, $sha256)

  if (-not [string]::IsNullOrWhiteSpace($DesktopCopyDir)) {
    New-Item -ItemType Directory -Path $DesktopCopyDir -Force | Out-Null
    $dst = Join-Path $DesktopCopyDir $item.Name
    Copy-Item -LiteralPath $item.FullName -Destination $dst -Force
    $dstSha = (Get-FileHash -LiteralPath $dst -Algorithm SHA256).Hash
    if ($dstSha -ne $sha256) {
      throw "Portable desktop copy SHA-256 mismatch: expected=$sha256 actual=$dstSha"
    }
    Write-Output ("PORTABLE_DESKTOP_COPY=PASS path={0} sha256={1}" -f $dst, $dstSha)
  }
} finally {
  if (Test-Path -LiteralPath $stageRoot) {
    Remove-Item -LiteralPath $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
  }
}
