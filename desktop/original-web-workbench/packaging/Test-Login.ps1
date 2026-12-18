param([string]$AppDir)
$ErrorActionPreference='Stop'
$temp=$env:RUNNER_TEMP
$evidence="$temp/login-evidence"
Remove-Item "$temp/login-ready.txt" -ErrorAction SilentlyContinue
$p=Start-Process node -PassThru -ArgumentList "$env:GITHUB_WORKSPACE/desktop/screenshots/login-fixture.mjs" -RedirectStandardError "$temp/login-fixture-errors.txt"
try {
    $deadline=[DateTime]::UtcNow.AddSeconds(30)
    while (!(Test-Path "$temp/login-ready.txt")) {
        if($p.HasExited -or [DateTime]::UtcNow -gt $deadline){throw ('Login fixture failed: '+(Get-Content "$temp/login-fixture-errors.txt" -Raw))}
        Start-Sleep -Milliseconds 200
    }
    $fixturePage=Invoke-WebRequest https://127.0.0.1/ -SkipCertificateCheck -NoProxy
    if($fixturePage.Content -notmatch 'id="login-form"'){throw 'Missing loopback login fixture'}
    # The isolated Windows runner records the real system setting in both states.
    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class RunnerMotion {
  [DllImport("user32.dll",EntryPoint="SystemParametersInfoW")]
  static extern bool Get(uint action,uint parameter,out int value,uint flags);
  [DllImport("user32.dll",EntryPoint="SystemParametersInfoW")]
  static extern bool Set(uint action,uint parameter,IntPtr value,uint flags);
  public static int Read(){
    int value;
    if(!Get(0x1042,0,out value,0))throw new Exception("Cannot read animation settings");
    return value;
  }
  public static void Write(int value){
    if(!Set(0x1043,0,new IntPtr(value),2))throw new Exception("Cannot set animation settings");
  }
}
'@
    $originalMotion=[RunnerMotion]::Read()
    try {
        $ffmpeg=python -c "import imageio_ffmpeg;print(imageio_ffmpeg.get_ffmpeg_exe())"
        foreach($mode in 'slow','fast','reduced'){
            [RunnerMotion]::Write([int]($mode -ne 'reduced'))
            if($mode -ne 'fast'){Invoke-WebRequest https://127.0.0.1/delay-next -SkipCertificateCheck -NoProxy | Out-Null}
            dotnet run --project "$PSScriptRoot/../tests/WindowEvidence" -c Release "-p:AppDir=$AppDir" -p:LoginAcceptance=true -- $AppDir "login-splash-$mode" $evidence "$temp/window-seed.js"
            if($LASTEXITCODE){throw "Splash check failed: $mode"}
            $video="$temp/splash-evidence/$mode.mp4"
            & $ffmpeg -hide_banner -loglevel error -y -f concat -safe 0 -i "$temp/splash-$mode/list.txt" -vf 'fps=25,pad=ceil(iw/2)*2:ceil(ih/2)*2' -c:v libx264 -pix_fmt yuv420p -preset veryfast -crf 15 -movflags +faststart $video
            if($LASTEXITCODE){throw "Splash recording failed: $mode"}
            & $ffmpeg -hide_banner -loglevel error -i $video -f null NUL
            if($LASTEXITCODE){throw "Splash MP4 failed to decode: $mode"}
        }
    }finally{[RunnerMotion]::Write($originalMotion)}
    foreach($phase in 'login-widget','login-cold','login-expired','login-lost','login-change','login-setup','login-offline','login-expired-offline','login-lost-offline'){
        if($phase -eq 'login-setup'){Invoke-WebRequest https://127.0.0.1/setup -SkipCertificateCheck -NoProxy | Out-Null}
        if($phase -eq 'login-offline'){Stop-Process -Id $p.Id -Force; $p.WaitForExit()}
        dotnet run --project "$PSScriptRoot/../tests/WindowEvidence" -c Release "-p:AppDir=$AppDir" -p:LoginAcceptance=true -- $AppDir $phase $evidence "$temp/window-seed.js"
        if($LASTEXITCODE){throw "Login check failed: $phase"}
    }
} finally {
    if(!$p.HasExited){Stop-Process -Id $p.Id -Force}
}
