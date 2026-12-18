#requires -Version 7.0
<#
.SYNOPSIS
原 Windows 用户离线救援一条旧原声。仅在本人已核实原主人、持有独立备份的编号和 SHA-256 时使用。
.DESCRIPTION
先退出客户端并断网。不要从待救援目录生成校验值。摘要只验证内容一致，不能证明账号身份。
只在此用户的本地目录另存一个新文件。删除副本即可撤销。不会归属账号、修改索引、入队或上传。
没有独立凭据时保留原件，勿从登录名、文件名或时间猜测归属。
#>
[CmdletBinding(SupportsShouldProcess,ConfirmImpact='High')]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{32}$')][string]$Id,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$ExpectedSha256
)
$ErrorActionPreference='Stop'
$root=[Environment]::GetFolderPath('LocalApplicationData')
if (!$IsWindows -or $root -notmatch '^[a-zA-Z]:\\' -or [IO.DriveInfo]::new([IO.Path]::GetPathRoot($root)).DriveType -ne 'Fixed') {
    throw '只支持 Windows 本机固定磁盘'
}
$dir=Join-Path $root "HaoduoyuDesktop/v1/WidgetRecordings/$Id"
$audio=Join-Path $dir '音频.mp3'
function Assert-LocalPath([string]$Path) {
    while ($Path) {
        if ([IO.File]::GetAttributes($Path) -band [IO.FileAttributes]::ReparsePoint) { throw '不跟随链接' }
        $Path=[IO.Path]::GetDirectoryName($Path)
    }
}
Assert-LocalPath $audio
$index=Join-Path $dir 'job.json'
if (!(Test-Path -LiteralPath $index)) { $index=Join-Path $dir 'capture.json' }
Assert-LocalPath $index
$job=Get-Content -LiteralPath $index -Raw | ConvertFrom-Json
if ($job.Id -ine $Id -or $job.RecordingScope) { throw '仅可核对这条旧版原声' }
$target=Join-Path $root "HaoduoyuDesktop/recovered-$Id.mp3"
if (!$PSCmdlet.ShouldProcess($target,'已核实原主人及独立备份，仅在本机另存一份原声')) { return }
$inputFile=[IO.File]::OpenRead($audio)
try {
    if ((Get-FileHash -InputStream $inputFile -Algorithm SHA256).Hash -ine $ExpectedSha256) { throw '备份校验不符' }
    $inputFile.Position=0
    $copy=[IO.File]::Open($target,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try { $inputFile.CopyTo($copy) } finally { $copy.Dispose() }
} finally { $inputFile.Dispose() }
$target
