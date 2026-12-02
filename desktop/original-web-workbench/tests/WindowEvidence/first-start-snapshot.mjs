// Writes the synthetic website's verified to-do window for the installed first-start scenario (CI only).
// The website must answer from the very first request, so the window is made before the app starts
// instead of inside the page. Usage: node first-start-snapshot.mjs <output.json>
import {writeFileSync} from 'node:fs';
import {syntheticRecentWindow, syntheticId} from '../../../../local-ui/tests/fixtures/release-workbench.mjs';
import {beijingDay} from '../../../../local-ui/frontend/web/local/common.mjs';

const [out] = process.argv.slice(2);
if (!out) throw new Error('Usage: node first-start-snapshot.mjs <output.json>');
// The scope the synthetic website reports (NetworkEvidence.Scope).
const scope = 'e'.repeat(64);
const day = beijingDay(Date.now());
const rows = [['todos', {source:'todo', entity_type:'todo', source_id:syntheticId(35), entity_id:'todo:' + syntheticId(35),
  date:day, text:'合成今日待办（首启）：核对桌面导入', completed:0, note:'合成备注'}]];
const snapshot = await syntheticRecentWindow({scope, day, rows});
snapshot.index.workbench_revision = 1;
snapshot.index.write_scope_guard = 'desktop-todo-expected-scope-v1';
writeFileSync(out, JSON.stringify({day, snapshot}));
console.log('synthetic website to-do window for ' + day + ' written to ' + out);
