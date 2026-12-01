[CmdletBinding()]param([string]$Phase,[string]$Evidence,[string]$Link)
$ErrorActionPreference='Stop'
$dir=Join-Path $Evidence $Phase
New-Item -ItemType Directory -Force $dir | Out-Null
if(!(Test-Path -LiteralPath $Link)){throw "Missing installed shortcut: $Link"}
$handler=Get-Item 'HKCU:\Software\Classes\haoduoyudesktoppreview\shell\open\command'
$command=$handler.GetValue('')
if($command -notmatch '^"(?<exe>[^"]+Haoduoyu\.OriginalUi\.exe)" "%1"$'){throw 'Invalid preview activation command'}
$appDir=Split-Path -LiteralPath $Matches.exe
if(!(Test-Path (Join-Path $appDir 'Haoduoyu.OriginalUi.dll'))){throw "Cannot find installed preview at $appDir"}
$project=Join-Path $PSScriptRoot '../tests/WindowEvidence/WindowEvidence.csproj'
dotnet run --project $project -c Release "-p:AppDir=$appDir" -- $appDir $Phase $dir "$env:RUNNER_TEMP/window-seed.js"
$scenarioExit=$LASTEXITCODE
if(!(Test-Path "$dir/frames/list.txt")){throw "Live $Phase window scenario produced no recording (exit $scenarioExit)"}
$ffmpeg=python -c "import imageio_ffmpeg;print(imageio_ffmpeg.get_ffmpeg_exe())"
& $ffmpeg -y -hide_banner -loglevel error -f concat -safe 0 -i "$dir/frames/list.txt" -vf fps=24 -c:v libx264 -pix_fmt yuv420p -preset veryfast -crf 21 -movflags +faststart "$dir/$Phase.mp4"
if($LASTEXITCODE -or !(Test-Path "$dir/$Phase.mp4")){throw 'H.264 capture encoding failed'}
Remove-Item "$dir/frames" -Recurse -Force
& $ffmpeg -hide_banner -loglevel error -i "$dir/$Phase.mp4" -f null NUL
if($LASTEXITCODE){throw 'Published MP4 did not decode to its final frame'}
& $ffmpeg -y -hide_banner -loglevel error -i "$dir/$Phase.mp4" -vf 'fps=1/3,scale=340:-1,tile=4x3' -frames:v 1 "$dir/overview.png"
if($LASTEXITCODE){throw 'Could not extract video contact sheet'}
if($scenarioExit){throw "Live $Phase window scenario failed with exit $scenarioExit"}
if($Phase -eq 'after'){
    dotnet run --no-build --project $project -c Release "-p:AppDir=$appDir" -- $appDir reopen $dir "$env:RUNNER_TEMP/window-seed.js"
    if($LASTEXITCODE){throw 'Reopened preview lost its window placement or zoom'}
    dotnet run --no-build --project $project -c Release "-p:AppDir=$appDir" -- $appDir close $dir "$env:RUNNER_TEMP/window-seed.js"
    if($LASTEXITCODE){throw 'Native close scenarios failed'}
}
