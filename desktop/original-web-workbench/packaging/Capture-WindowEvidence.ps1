[CmdletBinding()]param([string]$Phase,[string]$Evidence,[string]$Link)
$ErrorActionPreference='Stop'
$dir=Join-Path $Evidence $Phase
New-Item -ItemType Directory -Force $dir | Out-Null
$shortcut=(New-Object -ComObject WScript.Shell).CreateShortcut($Link)
$appDir=Split-Path $shortcut.TargetPath
if(!(Test-Path (Join-Path $appDir 'Haoduoyu.OriginalUi.dll'))){throw "Cannot find installed preview at $appDir"}
$project=Join-Path $PSScriptRoot '../tests/WindowEvidence/WindowEvidence.csproj'
dotnet run --project $project -c Release "-p:AppDir=$appDir" -- $appDir $Phase $dir "$env:RUNNER_TEMP/window-seed.js"
if($LASTEXITCODE){throw "Live $Phase window scenario failed"}
$ffmpeg=python -c "import imageio_ffmpeg;print(imageio_ffmpeg.get_ffmpeg_exe())"
& $ffmpeg -y -hide_banner -loglevel error -f concat -safe 0 -i "$dir/frames/list.txt" -vf fps=24 -c:v libx264 -pix_fmt yuv420p -preset veryfast -crf 21 -movflags +faststart "$dir/$Phase.mp4"
if($LASTEXITCODE -or !(Test-Path "$dir/$Phase.mp4")){throw 'H.264 capture encoding failed'}
Remove-Item "$dir/frames" -Recurse -Force
