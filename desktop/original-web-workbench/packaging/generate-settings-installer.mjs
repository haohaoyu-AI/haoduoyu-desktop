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
const required = ['App/Haoduoyu.OriginalUi.exe','App/Haoduoyu.OriginalUi.dll','Runtime/dotnet.exe'];
const appFiles = new Set([
  'Haoduoyu.OriginalUi.exe','Haoduoyu.OriginalUi.dll','Haoduoyu.OriginalUi.Policy.dll',
  'Haoduoyu.OriginalUi.deps.json','Haoduoyu.OriginalUi.runtimeconfig.json',
  'Haoduoyu.Core.dll','Haoduoyu.NativeSticky.Core.dll','Haoduoyu.NativeSticky.Wpf.dll',
  'Microsoft.Windows.SDK.NET.dll','WinRT.Runtime.dll','WebView2Loader.dll','runtimes/win-x64/native/WebView2Loader.dll',
  ...['Core','Wpf','WinForms'].flatMap(part => ['dll','xml'].map(ext => `Microsoft.Web.WebView2.${part}.${ext}`)),
  ...['index.html','page.css','page.js','catalog.mjs','history.mjs','safe-markdown.mjs','dom.mjs'].map(file => 'RecordingsPage/' + file),
  ...['app.js','favicon.svg','glass.css','index.html','manifest.webmanifest','memos.css','mobile.css','offline.css',
    'review.css','style.css','sw-update.css','tokens.css','workbench.css'].map(site => 'site/' + site)
]);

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
  const preview = manifest.profileProduct === 'HaoduoyuDesktopPreview';
  const production = preview || manifest.profileProduct === 'HaoduoyuDesktop';
  if ((!readonly && !production && manifest.profileProduct !== 'HaoduoyuSettingsCandidate') || !Array.isArray(manifest.files) || !manifest.files.length)
    throw Error('Unknown desktop workspace or missing payload inventory');
  const seen = new Set();
  const files = manifest.files.map(file => {
    const path = safePath(file.path);
    if (seen.has(path.toLowerCase())) throw Error('Duplicate payload path: ' + path);
    seen.add(path.toLowerCase());
    if (!Number.isSafeInteger(file.bytes) || file.bytes < 0 || !/^[a-f0-9]{64}$/i.test(file.sha256)) throw Error('Invalid payload digest');
    return {path,bytes:file.bytes,sha256:file.sha256.toLowerCase()};
  });
  const fixtures = files.filter(file => file.path.startsWith('App/TrialFiles/'));
  if (production && files.some(file => !file.path.startsWith('Runtime/') &&
      !(file.path.startsWith('App/') && appFiles.has(file.path.slice('App/'.length)))))
    throw Error('Production payload contains test files or workspace data');
  if (required.some(path => !seen.has(path.toLowerCase())) || (!production &&
      (!seen.has('open-settings-candidate.cmd') || !fixtures.some(file => file.path.endsWith('.json')))))
    throw Error('Candidate executable, runtime, launcher, or synthetic fixtures missing');
  const disk = inventory(packageRoot).sort();
  if (JSON.stringify(disk) !== JSON.stringify([...files.map(file=>file.path),'SHA256-manifest.json'].sort()))
    throw Error('Package inventory differs from the pinned manifest');
  for (const file of files) {
    const bytes = readFileSync(join(packageRoot,file.path));
    if (bytes.length !== file.bytes || hash(bytes) !== file.sha256) throw Error('Package hash mismatch: ' + file.path);
  }
  const manifestHash = hash(manifestBytes);
  if (readonly || production) {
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
  const title = preview ? '好多鱼工作台 体验版' : production ? '好多鱼工作台' : readonly ? `好多鱼 Windows 只读同步候选 ${revision}`.trimEnd() : '好多鱼 设置入口候选';
  const version = production ? '3.11.10' : readonly ? '3.0.2' : '0.1.1';
  const identity = `${version}${preview ? '-preview' : ''}-${manifestHash.slice(0,12)}`;
  const appId = manifest.profileProduct;
  const runKey=['Software','Microsoft','Windows','CurrentVersion','Run'].join(String.fromCharCode(92));
  const protocolKey = ['Software','Classes',appId.toLowerCase()].join(String.fromCharCode(92));
  const commandKey = [protocolKey,'shell','open','command'].join(String.fromCharCode(92));
  const registryKey = ['Software','Haoduoyu',family,'Installer',identity].join(String.fromCharCode(92));
  const productCode = guid((production ? 'haoduoyu-desktop-product:' : 'settings-candidate-product:') + manifestHash);
  const upgradeCode = guid(preview ? 'haoduoyu-desktop-preview-per-user-x64' : production ? 'haoduoyu-desktop-windows-per-user-x64' : 'settings-candidate-side-by-side:' + manifestHash);
  const previewUpgrade = guid('haoduoyu-desktop-preview-per-user-x64');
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
    `    <SummaryInformation Description="${production ? 'Haoduoyu Windows desktop' : 'Unsigned synthetic desktop candidate'}" />`,
    ...(preview ? ['    <MajorUpgrade AllowSameVersionUpgrades="yes" DowngradeErrorMessage="已安装较新体验版。" Schedule="afterInstallInitialize" />'] : production ? ['    <MajorUpgrade DowngradeErrorMessage="已安装较新版本的好多鱼工作台。" Schedule="afterInstallInitialize" />'] : []),
    ...(production && !preview ? [
      `    <Upgrade Id="${previewUpgrade}"><UpgradeVersion Minimum="3.1.0" IncludeMinimum="yes" Maximum="${version}" IncludeMaximum="yes" Property="RELATEDPREVIEWS" /></Upgrade>`
    ] : []),
    readonly || production ? '    <MediaTemplate EmbedCab="yes" CompressionLevel="none" />' : '    <MediaTemplate EmbedCab="yes" />',
    '    <Launch Condition="NOT ALLUSERS" Message="This package supports current-user installation only." />',
    '    <Launch Condition="VersionNT64" Message="64-bit Windows is required." />',
    ...(production ? [`    <Property Id="EXISTINGLOGIN"><RegistrySearch Id="ReadLoginChoice" Root="HKCU" Key="${runKey}" Name="${appId}" Type="raw" Bitness="always64" /></Property>`] : []),
    ...(production ? [`    <Property Id="EXISTINGWIDGETLOGIN"><RegistrySearch Id="ReadWidgetLoginChoice" Root="HKCU" Key="${runKey}" Name="${appId}.Widget" Type="raw" Bitness="always64" /></Property>`] : []),
    ...(production && !preview ? [
      `    <Property Id="PREVIEWLOGIN" Secure="yes"><RegistrySearch Id="ReadPreviewLogin" Root="HKCU" Key="${runKey}" Name="HaoduoyuDesktopPreview" Type="raw" Bitness="always64" /></Property>`,
      `    <Property Id="PREVIEWWIDGETLOGIN" Secure="yes"><RegistrySearch Id="ReadPreviewWidgetLogin" Root="HKCU" Key="${runKey}" Name="HaoduoyuDesktopPreview.Widget" Type="raw" Bitness="always64" /></Property>`,
    ] : []),
    '    <Property Id="MSIRESTARTMANAGERCONTROL" Value="Disable" />',
    '    <Property Id="REBOOT" Value="ReallySuppress" />',
    '    <Property Id="ARPNOMODIFY" Value="1" />',
    // The executable carries the same multi-size icon as the shortcuts and the tray.
    ...(production ? [
      `    <Icon Id="Workbench.exe" SourceFile="${xml(join(packageRoot,required[0]))}" />`,
      '    <Property Id="ARPPRODUCTICON" Value="Workbench.exe" />'
    ] : []),
    `    <Property Id="ARPCOMMENTS" Value="${production ? '好多鱼工作台。网站资料保存在本机的独立工作区。' : 'Unsigned synthetic candidate. No automatic launch, sync, migration, or updates. User data and TrialFiles are retained on uninstall.'}" />`,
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
    `      <Directory Id="CandidateMenuFolder" Name="${production ? title : title+' '+identity}">`,
    `        <Component Id="CandidateShortcut" Guid="${guid('shortcut:'+identity)}" Bitness="always64">`,
    `          <Shortcut Id="LaunchCandidate" Name="${title}" Target="${production ? '[#'+identifier('F_','App/Haoduoyu.OriginalUi.exe')+']' : '[CandidateInstallFolder]Open-Settings-Candidate.cmd'}" WorkingDirectory="CandidateInstallFolder"${production ? '><ShortcutProperty Key="System.AppUserModel.ID" Value="'+appId+'" /><ShortcutProperty Key="System.AppUserModel.ToastActivatorCLSID" Value="{'+guid('protocol-toast:'+appId)+'}" /></Shortcut>' : ' />'}`,
    ...(preview ? [`          <RegistryValue Root="HKCU" Key="${runKey}" Name="${appId}" Type="string" Value="[EXISTINGLOGIN]" />`] : []),
    ...(production ? [
      `          <RegistryValue Root="HKCU" Key="${protocolKey}" Type="string" Value="URL:${appId}" />`,
      `          <RegistryValue Root="HKCU" Key="${protocolKey}" Name="URL Protocol" Type="string" Value="" />`,
      `          <RegistryValue Root="HKCU" Key="${commandKey}" Type="string" Value="&quot;[#${identifier('F_','App/Haoduoyu.OriginalUi.exe')}]&quot; &quot;%1&quot;" />`
    ] : []),
    '          <RemoveFolder Id="RemoveCandidateMenu" On="uninstall" />',
    `          <RegistryValue Root="HKCU" Key="${xml(registryKey)}" Name="Shortcut" Type="integer" Value="1" KeyPath="yes" />`,
    '        </Component>',
    // The widget's sign-in entry names the versioned program folder, which this install replaces.
    // Keep the owner's choice, but point it at this build's program.
    ...(production && !preview ? [
      `        <Component Id="MainLogin" Guid="${guid('main-login:'+identity)}" Condition="EXISTINGLOGIN OR PREVIEWLOGIN" Bitness="always64">`,
      `          <RegistryValue Root="HKCU" Key="${runKey}" Name="${appId}" Type="string" Value="&quot;[#${identifier('F_','App/Haoduoyu.OriginalUi.exe')}]&quot;" />`,
      `          <RegistryValue Root="HKCU" Key="${xml(registryKey)}" Name="MainLogin" Type="integer" Value="1" KeyPath="yes" />`,
      '        </Component>',
      `        <Component Id="MainLoginOff" Guid="${guid('main-login-off:'+identity)}" Condition="NOT (EXISTINGLOGIN OR PREVIEWLOGIN)" Bitness="always64">`,
      `          <RegistryValue Root="HKCU" Key="${runKey}" Name="${appId}" Type="string" Value="[EXISTINGLOGIN]" />`,
      `          <RegistryValue Root="HKCU" Key="${xml(registryKey)}" Name="MainLoginOff" Type="integer" Value="1" KeyPath="yes" />`,
      '        </Component>',
    ] : []),
    ...(production ? [
      `        <Component Id="WidgetLogin" Guid="${guid('widget-login:'+identity)}" Condition="${preview ? 'EXISTINGWIDGETLOGIN' : 'EXISTINGWIDGETLOGIN OR PREVIEWWIDGETLOGIN'}" Bitness="always64">`,
      `          <RegistryValue Root="HKCU" Key="${runKey}" Name="${appId}.Widget" Type="string" Value="&quot;[#${identifier('F_','App/Haoduoyu.OriginalUi.exe')}]&quot; --widget" />`,
      `          <RegistryValue Root="HKCU" Key="${xml(registryKey)}" Name="WidgetLogin" Type="integer" Value="1" KeyPath="yes" />`,
      '        </Component>',
      // Otherwise the install still owns the entry's name (as it does the main sign-in entry), so an entry
      // the owner turns on after installing is removed on uninstall instead of pointing at a deleted program.
      `        <Component Id="WidgetLoginOff" Guid="${guid('widget-login-off:'+identity)}" Condition="${preview ? 'NOT EXISTINGWIDGETLOGIN' : 'NOT (EXISTINGWIDGETLOGIN OR PREVIEWWIDGETLOGIN)'}" Bitness="always64">`,
      `          <RegistryValue Root="HKCU" Key="${runKey}" Name="${appId}.Widget" Type="string" Value="[EXISTINGWIDGETLOGIN]" />`,
      `          <RegistryValue Root="HKCU" Key="${xml(registryKey)}" Name="WidgetLoginOff" Type="integer" Value="1" KeyPath="yes" />`,
      '        </Component>'] : []),
    '      </Directory>','    </StandardDirectory>',
    ...(production ? [
      '    <StandardDirectory Id="DesktopFolder">',
      `      <Component Id="DesktopShortcut" Guid="${guid('desktop-shortcut:'+identity)}" Bitness="always64">`,
      `        <Shortcut Id="LaunchDesktop" Name="${title}" Target="[#${identifier('F_','App/Haoduoyu.OriginalUi.exe')}]" WorkingDirectory="CandidateInstallFolder" />`,
      `        <RegistryValue Root="HKCU" Key="${xml(registryKey)}" Name="DesktopShortcut" Type="integer" Value="1" KeyPath="yes" />`,
      '      </Component>','    </StandardDirectory>'
    ] : []),
    `    <Feature Id="SettingsCandidate" Title="${production ? title : 'Synthetic settings candidate'}" Level="1">`,
    '      <ComponentGroupRef Id="CandidatePayload" />','      <ComponentRef Id="CandidateShortcut" />',
    ...(production ? ['      <ComponentRef Id="DesktopShortcut" />'] : []),
    ...(production && !preview ? ['      <ComponentRef Id="MainLogin" />','      <ComponentRef Id="MainLoginOff" />'] : []),
    ...(production ? ['      <ComponentRef Id="WidgetLogin" />','      <ComponentRef Id="WidgetLoginOff" />'] : []),'    </Feature>',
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
  const report = {schema:'haoduoyu-settings-installer-input-v1',delivery_kind:preview ? 'windows_desktop_preview' : production ? 'windows_desktop' : 'unsigned_synthetic_candidate',version,identity,
    product_code:productCode,upgrade_code:upgradeCode,package_root:packageRoot,manifest_sha256:manifestHash,
    install_directory:`%LOCALAPPDATA%\\Programs\\Haoduoyu\\${family}\\${identity}`,
    data_directory:`%LOCALAPPDATA%\\${manifest.profileProduct}\\v1`,data_directory_owned:false,
    side_by_side:preview || !production,automatic_launch:false,automatic_sync:production,automatic_updates:false,
    retained_trial_files:files.filter(file=>file.path.startsWith('App/TrialFiles/')).map(file=>file.path),files};
  writeFileSync(join(outputRoot,'installer-input.json'),JSON.stringify(report,null,2)+'\n');
  return report;
}

if (process.argv[1] && import.meta.url === pathToFileURL(resolve(process.argv[1])).href) {
  if (process.argv.length !== 4) throw Error('Usage: node generate-settings-installer.mjs <package-root> <new-output-root>');
  const report = generate({packageRoot:process.argv[2],outputRoot:process.argv[3]});
  console.log(`Validated ${report.files.length} files; generated ${report.delivery_kind} installer source: ${report.identity}`);
}
