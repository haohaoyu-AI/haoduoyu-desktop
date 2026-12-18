# Optional PR-only envelope for installed Windows evidence. The runner receives only
# the public encryption certificate. Never fall back to publishing plaintext.
param([Parameter(Mandatory)][string]$Folder)
$ErrorActionPreference='Stop'
$payload=Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw | ConvertFrom-Json
if($payload.pull_request.body -notmatch '<!-- desktop-evidence-key:([A-Za-z0-9+/=]+) -->'){throw 'Missing evidence recipient'}
$der=[Convert]::FromBase64String($Matches[1])
$temp=$env:RUNNER_TEMP
$cert=Join-Path $temp 'recipient.pem'
[IO.File]::WriteAllText($cert,"-----BEGIN CERTIFICATE-----`n"+[Convert]::ToBase64String($der,[Base64FormattingOptions]::InsertLineBreaks)+"`n-----END CERTIFICATE-----`n")
$root=Join-Path $temp $Folder
if(!(Test-Path $root)){throw 'No installed walkthrough evidence'}
$zip=Join-Path $temp 'walkthrough.zip'
# Skip the raw video frames. Include only the synthetic screenshots and reports.
@'
import pathlib, sys, zipfile
root = pathlib.Path(sys.argv[1])
with zipfile.ZipFile(sys.argv[2], "w") as evidence:
    for path in root.rglob("*"):
        if path.suffix.lower() in {".png", ".txt", ".mp4", ".xml"} and not path.parent.name.endswith("frames"):
            evidence.write(path, path.relative_to(root))
    if not evidence.namelist():
        raise RuntimeError("No evidence files")
'@ | python - $root $zip
if($LASTEXITCODE){throw 'Evidence archive failed'}
openssl cms -encrypt -binary -aes-256-cbc -in $zip -outform DER -out "$temp/walkthrough.cms" $cert
if($LASTEXITCODE){throw 'Could not seal evidence'}
