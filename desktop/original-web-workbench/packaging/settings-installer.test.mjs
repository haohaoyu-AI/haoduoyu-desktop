import test from 'node:test';
import assert from 'node:assert/strict';
import {createHash} from 'node:crypto';
import {mkdtempSync,mkdirSync,writeFileSync,readFileSync} from 'node:fs';
import {join,dirname} from 'node:path';
import {tmpdir} from 'node:os';
import {generate} from './generate-settings-installer.mjs';

const digest = bytes => createHash('sha256').update(bytes).digest('hex');
function fixture(production = false) {
  const root=mkdtempSync(join(tmpdir(),'haoduoyu-installer-source-test-'));
  const packageRoot=join(root,'package');mkdirSync(packageRoot);
  const paths=['App/Haoduoyu.OriginalUi.exe','App/Haoduoyu.OriginalUi.dll','Runtime/dotnet.exe',
    ...(production ? ['App/Haoduoyu.OriginalUi.deps.json','App/Microsoft.Windows.SDK.NET.dll','App/WinRT.Runtime.dll'] :
      ['Open-Settings-Candidate.cmd','App/TrialFiles/synthetic-import.json'])];
  const files=paths.map(path=>{
    const bytes=Buffer.from(path.endsWith('.deps.json') ? JSON.stringify({
      runtimeTarget:{name:'windows'},targets:{windows:{sdk:{runtime:{'Microsoft.Windows.SDK.NET.dll':{},'WinRT.Runtime.dll':{}}}}}
    }) : 'synthetic packaging fixture: '+path);
    mkdirSync(dirname(join(packageRoot,path)),{recursive:true});writeFileSync(join(packageRoot,path),bytes);
    return {path,bytes:bytes.length,sha256:digest(bytes)};
  });
  const manifest={profileProduct:production?'HaoduoyuDesktop':'HaoduoyuSettingsCandidate',files};
  const save=()=>writeFileSync(join(packageRoot,'SHA256-manifest.json'),JSON.stringify(manifest));save();
  return {packageRoot,outputRoot:join(root,'source'),manifest,save};
}
test('candidate installer is separate per-user and does not own profile data or start anything',()=>{
  const f=fixture(),report=generate(f),source=readFileSync(join(f.outputRoot,'SettingsCandidate.wxs'),'utf8');
  assert.match(source,/Scope="perUser"/);assert.match(report.install_directory,/Programs\\Haoduoyu\\SettingsCandidate\\0\.1\.1-/);
  assert.equal(report.data_directory_owned,false);assert.equal(report.automatic_sync,false);assert.equal(report.automatic_launch,false);
  assert.equal(report.side_by_side,true);assert.doesNotMatch(source,/<(?:CustomAction|RemoveFile|MajorUpgrade|ServiceInstall|Environment)\b/);
  assert.doesNotMatch(source,/Name="(?:HaoduoyuTrial|HaoduoyuCandidate|v1)"/);
  assert.match(source,/Permanent="yes" NeverOverwrite="yes"/);assert.equal(report.retained_trial_files.length,1);
  const registryKey=['Software','Haoduoyu','SettingsCandidate','Installer',report.identity].join(String.fromCharCode(92));
  assert.ok(source.includes(`Key="${registryKey}"`));assert.ok(!source.includes('${identity}'));
});
test('tampered file bytes stop generation before installer source is written',()=>{
  const f=fixture();writeFileSync(join(f.packageRoot,'App/Haoduoyu.OriginalUi.dll'),'tampered');
  assert.throws(()=>generate(f),/hash mismatch/);
});
test('unlisted files including user saves are not bundled',()=>{
  const f=fixture();writeFileSync(join(f.packageRoot,'App/TrialFiles/user-backup.json'),'must not distribute');
  assert.throws(()=>generate(f),/inventory differs/);
});
test('manifest cannot smuggle paths outside package or profile contents',()=>{
  for(const path of ['../secret','App/../../secret','C:/secret','App/WebView2/data','App/Recovery/data']) {
    const f=fixture();f.manifest.files[0].path=path;f.save();
    assert.throws(()=>generate(f),/Unsafe|User data/);
  }
});
test('existing daily or old trial packages cannot become this candidate installer',()=>{
  for(const profileProduct of ['Haoduoyu','HaoduoyuTrial','HaoduoyuCandidate']) {
    const f=fixture();f.manifest.profileProduct=profileProduct;f.save();
    assert.throws(()=>generate(f),/Unknown desktop workspace/);
  }
});
test('case alias inventory and output inside package are rejected',()=>{
  const f=fixture();f.manifest.files.push({...f.manifest.files[0],path:f.manifest.files[0].path.toUpperCase()});f.save();
  assert.throws(()=>generate(f),/Unexpected|Duplicate/);
  const g=fixture();assert.throws(()=>generate({...g,outputRoot:join(g.packageRoot,'generated')}),/outside/);
});
test('different payloads retain distinct side-by-side installation identities',()=>{
  const a=fixture(),b=fixture();b.manifest.note='new source';b.save();
  const first=generate(a),second=generate(b);
  assert.notEqual(first.product_code,second.product_code);assert.notEqual(first.install_directory,second.install_directory);
  assert.notEqual(first.upgrade_code,second.upgrade_code);
});
test('production rejects candidate launchers and synthetic fixtures even with correct hashes',()=>{
  const f=fixture();f.manifest.profileProduct='HaoduoyuDesktop';f.save();
  assert.throws(()=>generate(f),/Production payload/);
});
test('production shortcuts share one executable and stable upgrade family outside all candidate workspaces',()=>{
  const a=fixture(true),b=fixture(true);b.manifest.note='changed production program';b.save();
  const first=generate(a),second=generate(b),candidate=generate(fixture());
  assert.notEqual(first.product_code,second.product_code);
  assert.equal(first.upgrade_code,second.upgrade_code);
  assert.notEqual(first.upgrade_code,candidate.upgrade_code);
  assert.equal(first.data_directory,'%LOCALAPPDATA%\\HaoduoyuDesktop\\v1');
  assert.deepEqual(first.retained_trial_files,[]);
  const wxs=readFileSync(join(a.outputRoot,'SettingsCandidate.wxs'),'utf8');
  assert.match(wxs,/<MajorUpgrade /);
  assert.equal(first.version,'3.11.10');
  assert.match(wxs,/<Upgrade Id="83ED3759-2397-5AC6-8A0F-8AE30817D7BF"><UpgradeVersion[^>]+Maximum="3.11.10" IncludeMaximum="yes"/);
  assert.equal(first.automatic_sync,true);
  assert.match(wxs,/<StandardDirectory Id="DesktopFolder">/);
  assert.match(wxs,/<Icon Id="Workbench\.exe" SourceFile="[^"]*Haoduoyu\.OriginalUi\.exe"/);
  assert.match(wxs,/<Property Id="ARPPRODUCTICON" Value="Workbench\.exe"/);
  assert.match(wxs,/<Shortcut Id="LaunchDesktop" Name="好多鱼工作台" Target="\[#F_[a-f0-9]+\]"/);
  assert.doesNotMatch(wxs,/下载网站资料|--import-website/);
  assert.doesNotMatch(wxs,/Open-Settings-Candidate|TrialFiles|<CustomAction /);
});
