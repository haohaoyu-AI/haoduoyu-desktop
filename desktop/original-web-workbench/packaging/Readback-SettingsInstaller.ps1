[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$MsiPath,
    [Parameter(Mandatory)][string]$InputManifest,
    [Parameter(Mandatory)][string]$EvidenceRoot,
    [Parameter(Mandatory)][string]$WixPath
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$candidateInput = Get-Content -LiteralPath $InputManifest -Raw | ConvertFrom-Json
$preview = $candidateInput.delivery_kind -ceq 'windows_desktop_preview'
$production = $preview -or $candidateInput.delivery_kind -ceq 'windows_desktop'
$family = 'SettingsCandidate'
$title = '好多鱼 设置入口候选'
if ($preview) {
    $family = 'DesktopPreview'
    $title = '好多鱼工作台 体验版'
    if ($candidateInput.data_directory -cne '%LOCALAPPDATA%\HaoduoyuDesktopPreview\v1' -or
        $candidateInput.version -ne '3.11.10') { throw 'Unexpected preview identity.' }
} elseif ($production) {
    $family = 'Desktop'
    $title = '好多鱼工作台'
    if ($candidateInput.data_directory -cne '%LOCALAPPDATA%\HaoduoyuDesktop\v1') { throw 'Unexpected production data directory.' }
} elseif ($candidateInput.data_directory -ceq '%LOCALAPPDATA%\HaoduoyuWindowsPreview20261118\v1') {
    $family = 'WindowsPreview20261118'
    $title = '好多鱼 Windows 只读同步候选'
} elseif ($candidateInput.data_directory -ceq '%LOCALAPPDATA%\HaoduoyuWindowsPreview20261118R2\v1') {
    $family = 'WindowsPreview20261118R2'
    $title = '好多鱼 Windows 只读同步候选 R2'
} elseif ($candidateInput.data_directory -ceq '%LOCALAPPDATA%\HaoduoyuWindowsPreview20261118R3\v1') {
    $family = 'WindowsPreview20261118R3'
    $title = '好多鱼 Windows 只读同步候选 R3'
} elseif ($candidateInput.data_directory -ceq '%LOCALAPPDATA%\HaoduoyuWindowsPreview20261118R3.1\v1') {
    $family = 'WindowsPreview20261118R3.1'
    $title = '好多鱼 Windows 只读同步候选 R3.1'
}
$EvidenceRoot = [IO.Path]::GetFullPath($EvidenceRoot)
if (Test-Path -LiteralPath $EvidenceRoot) { throw 'Readback output already exists.' }
New-Item -ItemType Directory -Path $EvidenceRoot | Out-Null
$sourcePath = Join-Path $EvidenceRoot 'decompiled.wxs'
$exportRoot = Join-Path $EvidenceRoot 'exported'
# Decompiles/extracts an MSI database; it never invokes Windows Installer installation.
& $WixPath msi decompile $MsiPath -x $exportRoot -o $sourcePath 2>&1 |
    Tee-Object -FilePath (Join-Path $EvidenceRoot 'decompile.log')
if ($LASTEXITCODE -ne 0) { throw 'MSI decompilation failed.' }
[xml]$xml = Get-Content -LiteralPath $sourcePath -Raw
$ns = [Xml.XmlNamespaceManager]::new($xml.NameTable)
$ns.AddNamespace('w','http://wixtoolset.org/schemas/v4/wxs')
$package = $xml.SelectSingleNode('/w:Wix/w:Package',$ns)
if ($package.GetAttribute('Scope') -ne 'perUser' -or
    $package.GetAttribute('ProductCode').Trim('{}') -ine $candidateInput.product_code -or
    $package.GetAttribute('UpgradeCode').Trim('{}') -ine $candidateInput.upgrade_code -or
    $package.GetAttribute('Name') -ne "$title $($candidateInput.identity)") {
    throw 'Compiled installer identity or scope differs.'
}
if ($preview -and ($package.GetAttribute('Version') -ne '3.11.10' -or $candidateInput.upgrade_code -ieq 'c5979d93-b039-5389-8f05-872676f842a3')) {
    throw 'Preview MSI must be isolated from the 3.0.5 upgrade family.'
}
if ($xml.SelectNodes('//w:CustomAction|//w:RemoveFile|//w:Environment|//w:ServiceInstall',$ns).Count -ne 0) {
    throw 'Unexpected launch/removal/upgrade resources in MSI.'
}
$upgrades = $xml.SelectNodes('//w:MajorUpgrade|//w:Upgrade',$ns)
if (!$production -and $upgrades.Count) { throw 'Candidate MSI may not upgrade another program.' }
if ($production) {
    if (!$upgrades.Count) { throw 'Production update family is missing.' }
    foreach ($rule in $xml.SelectNodes('//w:Upgrade',$ns)) {
        if (!$preview -and $rule.GetAttribute('Id').Trim('{}') -ieq '83ed3759-2397-5ac6-8a0f-8ae30817d7bf' -and
            $rule.SelectSingleNode('w:UpgradeVersion[@Property="RELATEDPREVIEWS"]',$ns).GetAttribute('Maximum') -eq $candidateInput.version) { continue }
        if ($rule.GetAttribute('Id').Trim('{}') -ine $candidateInput.upgrade_code) { throw 'Unexpected upgrade family.' }
    }
}
$directories = $xml.SelectNodes('//w:Directory',$ns)
if (@($directories | Where-Object { $_.GetAttribute('Name') -in @('v1','HaoduoyuTrial','HaoduoyuCandidate','HaoduoyuSettingsCandidate') }).Count -ne 0) {
    throw 'Installer must not own a workspace directory.'
}
$familyNode = $xml.SelectSingleNode('//w:Directory[@Id="CandidateFamilyFolder"]',$ns)
if ($familyNode.GetAttribute('Name') -cne $family) { throw 'Unexpected installation directory.' }
$registryKey = "Software\Haoduoyu\$family\Installer\" + $candidateInput.identity
$appTarget = '[#F_' + [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes('app/haoduoyu.originalui.exe'))).ToLowerInvariant().Substring(0,32) + ']'
$widgetOn = if ($preview) { 'EXISTINGWIDGETLOGIN' } else { 'EXISTINGWIDGETLOGIN OR PREVIEWWIDGETLOGIN' }
$widgetOff = if ($preview) { 'NOT EXISTINGWIDGETLOGIN' } else { 'NOT (EXISTINGWIDGETLOGIN OR PREVIEWWIDGETLOGIN)' }
foreach ($entry in $xml.SelectNodes('//w:RegistryValue',$ns)) {
    if ($production -and !$preview -and $entry.GetAttribute('Root') -eq 'HKCU' -and
        $entry.GetAttribute('Key') -ceq 'Software\Microsoft\Windows\CurrentVersion\Run' -and $entry.GetAttribute('Name') -ceq 'HaoduoyuDesktop' -and
        $entry.ParentNode.GetAttribute('Condition') -ceq 'EXISTINGLOGIN OR PREVIEWLOGIN' -and $entry.GetAttribute('Value') -ceq ('"' + $appTarget + '"')) { continue }
    if ($production -and $entry.GetAttribute('Root') -eq 'HKCU' -and $entry.GetAttribute('Key') -ceq 'Software\Microsoft\Windows\CurrentVersion\Run' -and
        $entry.GetAttribute('Name') -ceq ('Haoduoyu' + $family) -and $entry.GetAttribute('Value') -ceq '[EXISTINGLOGIN]') { continue }
    if ($production -and $entry.GetAttribute('Root') -eq 'HKCU' -and $entry.GetAttribute('Key') -ceq 'Software\Microsoft\Windows\CurrentVersion\Run' -and
        $entry.GetAttribute('Name') -ceq ('Haoduoyu' + $family + '.Widget') -and $entry.GetAttribute('Value') -ceq ('"' + $appTarget + '" --widget') -and
        $entry.ParentNode.LocalName -ceq 'Component' -and $entry.ParentNode.GetAttribute('Condition') -ceq $widgetOn) { continue }
    # Without an earlier choice the install only owns the entry's name, so uninstall removes a later one.
    if ($production -and $entry.GetAttribute('Root') -eq 'HKCU' -and $entry.GetAttribute('Key') -ceq 'Software\Microsoft\Windows\CurrentVersion\Run' -and
        $entry.GetAttribute('Name') -ceq ('Haoduoyu' + $family + '.Widget') -and $entry.GetAttribute('Value') -ceq '[EXISTINGWIDGETLOGIN]' -and
        $entry.ParentNode.LocalName -ceq 'Component' -and $entry.ParentNode.GetAttribute('Condition') -ceq $widgetOff) { continue }
    $protocol = 'Software\Classes\haoduoyu' + $family.ToLowerInvariant()
    if ($production -and $entry.GetAttribute('Root') -eq 'HKCU' -and $entry.GetAttribute('Key') -cin @($protocol, "$protocol\shell\open\command")) { continue }
    if ($entry.GetAttribute('Root') -ne 'HKCU' -or $entry.GetAttribute('Key') -cne $registryKey) {
        throw 'Installer registry write escaped its candidate identity.'
    }
}
$shortcut = $xml.SelectNodes('//w:Shortcut',$ns)
if ($production) {
    $target = '[#F_' + [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes('app/haoduoyu.originalui.exe'))).ToLowerInvariant().Substring(0,32) + ']'
    $normal = $xml.SelectSingleNode('//w:Shortcut[@Id="LaunchCandidate"]',$ns)
    $desktop = $xml.SelectSingleNode('//w:StandardDirectory[@Id="DesktopFolder"]/w:Component/w:Shortcut[@Id="LaunchDesktop"]',$ns)
    if ($shortcut.Count -ne 2 -or !$normal -or !$desktop -or
        $normal.GetAttribute('Target') -cne $target -or $normal.GetAttribute('Arguments') -or
        $desktop.GetAttribute('Target') -cne $target -or $desktop.GetAttribute('Arguments')) {
        throw 'Production shortcuts must launch the workbench from Start and the desktop.'
    }
} elseif ($shortcut.Count -ne 1 -or $shortcut[0].GetAttribute('Target') -ne '[CandidateInstallFolder]Open-Settings-Candidate.cmd') {
    throw 'Unexpected installer launch shortcut.'
}
$files = $xml.SelectNodes('//w:File',$ns)
if ($files.Count -ne $candidateInput.files.Count) { throw 'Embedded file count differs from input.' }
$verified = 0
foreach ($file in $candidateInput.files) {
    $normalized = $file.path.Replace('\','/').ToLowerInvariant()
    $id = 'F_' + [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($normalized))).ToLowerInvariant().Substring(0,32)
    $node = $xml.SelectSingleNode("//w:File[@Id='$id']",$ns)
    if ($null -eq $node) { throw "Missing compiled file: $($file.path)" }
    $embedded = Join-Path $exportRoot ('File\' + $id)
    if (!(Test-Path -LiteralPath $embedded -PathType Leaf) -or (Get-Item -LiteralPath $embedded).Length -ne $file.bytes -or
        (Get-FileHash -LiteralPath $embedded).Hash -ine $file.sha256) { throw "Embedded bytes differ: $($file.path)" }
    $names = [Collections.Generic.List[string]]::new()
    $parent = $node.ParentNode.ParentNode
    while ($parent.LocalName -eq 'Directory' -and $parent.GetAttribute('Id') -ne 'CandidateInstallFolder') {
        $names.Insert(0,$parent.GetAttribute('Name')); $parent = $parent.ParentNode
    }
    if ($parent.GetAttribute('Id') -ne 'CandidateInstallFolder') { throw 'File escaped versioned installation directory.' }
    $names.Add($node.GetAttribute('Name'))
    if (($names -join '/') -cne $file.path.Replace('\','/')) { throw "Compiled destination differs: $($file.path)" }
    if ($file.path.StartsWith('App/TrialFiles/')) {
        if ($node.ParentNode.GetAttribute('Permanent') -ne 'yes' -or $node.ParentNode.GetAttribute('NeverOverwrite') -ne 'yes') {
            throw 'TrialFiles retention is missing.'
        }
    }
    $verified++
}
$summary = [ordered]@{schema='haoduoyu-settings-installer-readback-v1';passed=$true;verified_files=$verified;
    scope='perUser';versioned_install=$true;profile_directory_owned=$false;trial_files_retained=(!$production);
    custom_actions=0;wildcard_file_removals=0;automatic_upgrade_removals=[int]$production;
    upgrade_family_rules=$upgrades.Count;application_launched=$false;installed=$false}
$summary | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $EvidenceRoot 'result.json') -Encoding utf8NoBOM
Write-Output "Read back $verified embedded payload files; no installation was executed."
