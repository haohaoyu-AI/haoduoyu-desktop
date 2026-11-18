import {createHash} from 'node:crypto';
import {existsSync, lstatSync, mkdirSync, readFileSync, readdirSync, realpathSync, writeFileSync} from 'node:fs';
import {isAbsolute, join, relative, resolve, sep} from 'node:path';
import {pathToFileURL} from 'node:url';

const hash = bytes => createHash('sha256').update(bytes).digest('hex');
const xml = value => String(value).replace(/[&<>"']/g, ch => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&apos;'}[ch]));
const identifier = (prefix, value) => prefix + hash(value.toLowerCase()).slice(0,32);
const guid = value => {
  const chars = hash(value).slice(0,32).split(''); chars[12] = '5'; chars[16] = '8';
  const h = chars.join('').toUpperCase();
  return `${h.slice(0,8)}-${h.slice(8,12)}-${h.slice(12,16)}-${h.slice(16,20)}-${h.slice(20)}`;
};
const required = ['App/Haoduoyu.OriginalUi.exe','App/Haoduoyu.OriginalUi.dll','Runtime/dotnet.exe','Open-Settings-Candidate.cmd'];

function safePath(value) {
  if (typeof value !== 'string') throw Error('Invalid payload path');
  const normalized = value.replaceAll('\\','/');
  if (!normalized || isAbsolute(normalized) || normalized.split('/').some(part => !part || part === '.' || part === '..' ||
      /[\x00-\x1f<>:"|?*]/.test(part) || /[$!]\(/.test(part) || /[. ]$/.test(part) || /^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)/i.test(part)))
    throw Error('Unsafe payload path: ' + value);
  if (!normalized.startsWith('App/') && !normalized.startsWith('Runtime/') && normalized !== 'Open-Settings-Candidate.cmd')
    throw Error('Unexpected package file: ' + value);
  if (normalized.split('/').some(part => /^(?:WebView2|EBWebView|Recovery|userdata|workspace|workspaces)$/i.test(part)))
    throw Error('User data must not be installer payload: ' + value);
  return normalized;
}
function inventory(root, prefix = '') {
  return readdirSync(join(root,prefix),{withFileTypes:true}).flatMap(entry => {
    const path = prefix ? `${prefix}/${entry.name}` : entry.name;
    const info = lstatSync(join(root,path));
    if (info.isSymbolicLink() || info.nlink > 1) throw Error('Linked payload is not allowed: ' + path);
    if (info.isDirectory()) return inventory(root,path);
    if (!info.isFile()) throw Error('Non-file payload: ' + path);
    return [path];
  });
}

// Generation and package compilation do not install, launch, or modify a user's app/data.
export function generate({packageRoot, outputRoot}) {
  packageRoot = resolve(packageRoot); outputRoot = resolve(outputRoot);
  if (realpathSync(packageRoot).toLowerCase() !== packageRoot.toLowerCase() || lstatSync(packageRoot).isSymbolicLink())
    throw Error('Package root must not traverse a link');
  const outRelative = relative(packageRoot,outputRoot);
  if (!outRelative || (!isAbsolute(outRelative) && outRelative !== '..' && !outRelative.startsWith('..' + sep)))
    throw Error('Output must be outside the immutable package');
  if (existsSync(outputRoot)) throw Error('Installer output already exists');
  const manifestBytes = readFileSync(join(packageRoot,'SHA256-manifest.json'));
  const manifest = JSON.parse(manifestBytes.toString('utf8').replace(/^\uFEFF/,''));
  const readonly = ['HaoduoyuWindowsPreview20261118', 'HaoduoyuWindowsPreview20261118R2', 'HaoduoyuWindowsPreview20261118R3', 'HaoduoyuWindowsPreview20261118R3.1'].includes(manifest.profileProduct);
  if ((!readonly && manifest.profileProduct !== 'HaoduoyuSettingsCandidate') || !Array.isArray(manifest.files) || !manifest.files.length)
    throw Error('Only the separate settings synthetic candidate may be packaged');
  const seen = new Set();
  const files = manifest.files.map(file => {
    const path = safePath(file.path);
    if (seen.has(path.toLowerCase())) throw Error('Duplicate payload path: ' + path);
    seen.add(path.toLowerCase());
    if (!Number.isSafeInteger(file.bytes) || file.bytes < 0 || !/^[a-f0-9]{64}$/i.test(file.sha256)) throw Error('Invalid payload digest');
    return {path,bytes:file.bytes,sha256:file.sha256.toLowerCase()};
  });
  if (required.some(path => !seen.has(path.toLowerCase())) || !files.some(file => file.path.startsWith('App/TrialFiles/') && file.path.endsWith('.json')))
    throw Error('Candidate executable, runtime, launcher, or synthetic fixtures missing');
  const disk = inventory(packageRoot).sort();
  if (JSON.stringify(disk) !== JSON.stringify([...files.map(file=>file.path),'SHA256-manifest.json'].sort()))
    throw Error('Package inventory differs from the pinned manifest');
  for (const file of files) {
    const bytes = readFileSync(join(packageRoot,file.path));
    if (bytes.length !== file.bytes || hash(bytes) !== file.sha256) throw Error('Package hash mismatch: ' + file.path);
  }
  const manifestHash = hash(manifestBytes);
  if (readonly) {
    const deps = JSON.parse(readFileSync(join(packageRoot,'App/Haoduoyu.OriginalUi.deps.json'),'utf8'));
    const runtime = Object.values(deps.targets[deps.runtimeTarget.name]).flatMap(component =>
      Object.keys(component.runtime ?? {}).map(path => path.split('/').at(-1)));
    for (const name of ['WinRT.Runtime.dll','Microsoft.Windows.SDK.NET.dll']) {
      if (!seen.has('app/' + name.toLowerCase()) || !runtime.includes(name))
        throw Error('Missing Windows runtime projection: ' + name);
    }
  }
  const family = manifest.profileProduct.slice('Haoduoyu'.length);
  const revision = family.slice('WindowsPreview20261118'.length);
  const title = readonly ? `好多鱼 Windows 只读同步候选 ${revision}`.trimEnd() : '好多鱼 设置入口候选';
  const version = readonly ? '3.0.2' : '0.1.1';
  const identity = `${version}-${manifestHash.slice(0,12)}`;
  const registryKey = ['Software','Haoduoyu',family,'Installer',identity].join(String.fromCharCode(92));
  const productCode = guid('settings-candidate-product:' + manifestHash);
  const upgradeCode = guid('settings-candidate-side-by-side:' + manifestHash);
  files.push({path:'SHA256-manifest.json',bytes:manifestBytes.length,sha256:manifestHash});
  files.sort((a,b)=>a.path.localeCompare(b.path,'en'));
  const directories = new Set(['']);
  for (const file of files) {
    let dir = file.path.includes('/') ? file.path.slice(0,file.path.lastIndexOf('/')) : '';
    while (dir) { directories.add(dir); dir = dir.includes('/') ? dir.slice(0,dir.lastIndexOf('/')) : ''; }
  }
  const dirId = path => path ? identifier('D_',path) : 'CandidateInstallFolder';
  const lines = ['<?xml version="1.0" encoding="utf-8"?>','<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs">',
    `  <Package Name="${title} ${identity}" Manufacturer="Haoduoyu" Version="${version}" Language="2052" Scope="perUser" ProductCode="${productCode}" UpgradeCode="${upgradeCode}" InstallerVersion="500" Compressed="yes">`,
    '    <SummaryInformation Description="Unsigned synthetic desktop candidate" />',
    readonly ? '    <MediaTemplate EmbedCab="yes" CompressionLevel="none" />' : '    <MediaTemplate EmbedCab="yes" />',
    '    <Launch Condition="NOT ALLUSERS" Message="This candidate supports current-user installation only." />',
    '    <Launch Condition="VersionNT64" Message="64-bit Windows is required." />',
    '    <Property Id="MSIRESTARTMANAGERCONTROL" Value="Disable" />',
    '    <Property Id="REBOOT" Value="ReallySuppress" />',
    '    <Property Id="ARPNOMODIFY" Value="1" />',
    '    <Property Id="ARPCOMMENTS" Value="Unsigned synthetic candidate. No automatic launch, sync, migration, or updates. User data and TrialFiles are retained on uninstall." />',
    '    <StandardDirectory Id="LocalAppDataFolder">',
    '      <Directory Id="CandidateProgramsFolder" Name="Programs">',
    '        <Directory Id="CandidateVendorFolder" Name="Haoduoyu">',
    `          <Directory Id="CandidateFamilyFolder" Name="${family}">`,
    `            <Directory Id="CandidateInstallFolder" Name="${identity}">`];
  function childDirs(parent,depth) {
    for (const dir of [...directories].filter(dir=>dir && (dir.includes('/') ? dir.slice(0,dir.lastIndexOf('/')) : '') === parent).sort()) {
      lines.push(`${' '.repeat(depth)}<Directory Id="${dirId(dir)}" Name="${xml(dir.slice(dir.lastIndexOf('/')+1))}">`);
      childDirs(dir,depth+2); lines.push(`${' '.repeat(depth)}</Directory>`);
    }
  }
  childDirs('',14);
  lines.push('            </Directory>','          </Directory>','        </Directory>','      </Directory>','    </StandardDirectory>',
    '    <StandardDirectory Id="ProgramMenuFolder">',
    `      <Directory Id="CandidateMenuFolder" Name="${title} ${identity}">`,
    `        <Component Id="CandidateShortcut" Guid="${guid('shortcut:'+identity)}" Bitness="always64">`,
    `          <Shortcut Id="LaunchCandidate" Name="${title}" Target="[CandidateInstallFolder]Open-Settings-Candidate.cmd" WorkingDirectory="CandidateInstallFolder" />`,
    '          <RemoveFolder Id="RemoveCandidateMenu" On="uninstall" />',
    `          <RegistryValue Root="HKCU" Key="${xml(registryKey)}" Name="Shortcut" Type="integer" Value="1" KeyPath="yes" />`,
    '        </Component>','      </Directory>','    </StandardDirectory>',
    '    <Feature Id="SettingsCandidate" Title="Synthetic settings candidate" Level="1">',
    '      <ComponentGroupRef Id="CandidatePayload" />','      <ComponentRef Id="CandidateShortcut" />','    </Feature>',
    '  </Package>','  <Fragment>','    <ComponentGroup Id="CandidatePayload">');
  for (const file of files) {
    const dir = file.path.includes('/') ? file.path.slice(0,file.path.lastIndexOf('/')) : '';
    const id = identifier('C_',file.path);
    // Synthetic fixtures share the user-selected save folder; never remove or replace them on maintenance.
    const retained = file.path.startsWith('App/TrialFiles/');
    lines.push(`      <Component Id="${id}" Guid="${guid(identity+':'+file.path.toLowerCase())}" Directory="${dirId(dir)}" Bitness="always64"${retained?' Permanent="yes" NeverOverwrite="yes"':''}>`,
      `        <File Id="${identifier('F_',file.path)}" Source="${xml(join(packageRoot,file.path))}" Name="${xml(file.path.slice(file.path.lastIndexOf('/')+1))}" />`,
      `        <RegistryValue Root="HKCU" Key="${xml(registryKey)}" Name="${id}" Type="integer" Value="1" KeyPath="yes" />`,
      '      </Component>');
  }
  // Only empty program directories are removable. No wildcard file removal and no data-directory resource.
  lines.push(`      <Component Id="EmptyProgramDirectories" Guid="${guid('directories:'+identity)}" Directory="CandidateInstallFolder" Bitness="always64">`,
    `        <RegistryValue Root="HKCU" Key="${xml(registryKey)}" Name="Directories" Type="integer" Value="1" KeyPath="yes" />`);
  for (const dir of [...directories].sort()) lines.push(`        <RemoveFolder Id="${identifier('R_',dir)}" Directory="${dirId(dir)}" On="uninstall" />`);
  lines.push('      </Component>','    </ComponentGroup>','  </Fragment>','</Wix>');
  mkdirSync(outputRoot,{recursive:true});
  writeFileSync(join(outputRoot,'SettingsCandidate.wxs'),lines.join('\n')+'\n');
  const report = {schema:'haoduoyu-settings-installer-input-v1',delivery_kind:'unsigned_synthetic_candidate',version,identity,
    product_code:productCode,upgrade_code:upgradeCode,package_root:packageRoot,manifest_sha256:manifestHash,
    install_directory:`%LOCALAPPDATA%\\Programs\\Haoduoyu\\${family}\\${identity}`,
    data_directory:`%LOCALAPPDATA%\\${manifest.profileProduct}\\v1`,data_directory_owned:false,
    side_by_side:true,automatic_launch:false,automatic_sync:false,automatic_updates:false,
    retained_trial_files:files.filter(file=>file.path.startsWith('App/TrialFiles/')).map(file=>file.path),files};
  writeFileSync(join(outputRoot,'installer-input.json'),JSON.stringify(report,null,2)+'\n');
  return report;
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  if (process.argv.length !== 4) throw Error('Usage: node generate-settings-installer.mjs <package-root> <new-output-root>');
  const report = generate({packageRoot:process.argv[2],outputRoot:process.argv[3]});
  console.log(`Validated ${report.files.length} files; generated unsigned synthetic installer source: ${report.identity}`);
}
