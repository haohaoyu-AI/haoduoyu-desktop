// Temporary Windows acceptance only. Reuse #553's synthetic fixture in a local D1.
// The released application and the web Worker are unmodified.
import {readFile, writeFile} from 'node:fs/promises';
if (process.env.GITHUB_ACTIONS!=='true' || process.env.RUNNER_OS!=='Windows') throw Error('Windows Actions only');
const path='desktop/screenshots/latest-website-fixture.mjs';
const source=await readFile(path,'utf8');
const harness=(await readFile('live-website/tests/history-recordings.test.mjs','utf8')).replaceAll('\r','').split('\n');
const pick=(a,b)=>harness.slice(a-1,b).join('\n');
if(!pick(262,262).startsWith("function resultDrive(")||!pick(323,323).includes('manifest.aliases.push'))throw Error('expected #553 fixture');
const sample=source.slice(source.indexOf('const tone = Buffer.alloc('),source.indexOf('const server = createServer('))
  .replaceAll('tone','sampleWav').replaceAll('90','42');
if (!sample.includes('const sampleWav = Buffer.alloc(')) throw Error('missing synthetic tone');
const seed=[sample,
 "await writeFile(resolve(temp,'sample.sha256'),createHash('sha256').update(sampleWav).digest('hex'));",
 "import assert from 'node:assert/strict';",
 "import {randomBytes} from 'node:crypto';",
 "const {digest}=await fromSite('src/security.mjs');",
 "const {normalizeManifestItems}=await fromSite('shared/history-recordings.mjs');",
 pick(12,15),pick(28,32),pick(262,282),
 "const other=items[1];",
 "const shortBody={schema_version:1,source_note_id:other.id,sha256:other.sha,",
 "suggested_display_title:other.suggested,review_required:true,ai_summary:'本次合成短文的摘要。',",
 "source_record:{source:'youdao',title:other.original,source_note_id:other.id,sha256:other.sha},",
 "transcription:{source_note_id:other.id,sha256:other.sha,transcript:shortText}};",
 "const second=put(other.file,other.id+'.json','results',shortBody);",
 "Object.assign(other,{checksum:second.sha256Checksum,size:Number(second.size)});",
 pick(283,306),
 "const shortText='合成观察记录。早晨观察植物的叶片，午后再记录温度和湿度。'.repeat(10)+'普通长度文末';",
 "import {appendFileSync} from 'node:fs';",
 "const sandbox={...env,HISTORY_RECORDINGS:'1',HISTORY_RECORDINGS_IMPORT_TOKEN:token,HISTORY_RECORDINGS_APPLY:'1',DRIVE_ARCHIVE_AUDIO:config};",
 "const post=(action,items,ticket)=>worker.fetch(new Request(app.origin+'/api/v1/history-recordings/import/'+action,{method:'POST',",
 "headers:{'Content-Type':'application/json',Authorization:'Bearer '+token,'X-History-Import-Version':'1'},body:JSON.stringify({items,ticket})}),sandbox);",
 pick(310,311),
 "    {...item(12),recorded_date:'2019-02-24',drive_rel_path:'2019-02/demo12.wav',sha256:digest(sampleWav)},",
 pick(313,323).replace('{...item(13),status:',"{...item(13),recorded_date:'2018-07-10',status:").replace("'needs_review'","'ready'").replace("suggested:i?null:","suggested:i?'合成叶片观察20190224':"),
 "env.HISTORY_RECORDINGS='1';env.DRIVE_ARCHIVE_AUDIO=config;",
 "const fakeAudio={month:{name:'2019-02',parents:['category'],trashed:false,mimeType:'application/vnd.google-apps.folder'},",
 " file12:{name:'demo12.wav',parents:['month'],trashed:false,mimeType:'audio/wav',size:String(sampleWav.length),version:'1',",
 " sha256Checksum:digest(sampleWav),capabilities:{canDownload:true}}};",
 "globalThis.fetch=async(url,init)=>{",
 " const u=new URL(url),id=u.pathname.split('/').at(-1);",
 " if(!Object.hasOwn(fakeAudio,id)) return send(url,init);",
 " assert.ok(!init.method||init.method==='GET');",
 " if(!u.searchParams.has('alt'))return Response.json(fakeAudio[id]);",
 " assert.equal(id,'file12');",
 " const range=new Headers(init.headers).get('Range');",
 " const [start,end]=range.slice(6).split('-').map(Number);",
 " assert.ok(start>=0&&end>=start&&end<sampleWav.length);",
 " return new Response(sampleWav.subarray(start,end+1),{status:206,headers:{'Content-Range':'bytes '+start+'-'+end+'/'+sampleWav.length}});",
 "};",
 "let detailCount=0, indexCount=0, audioCount=0;"
].join('\n');
const trace=[
 "      if (url.pathname.startsWith('/api/v1/history-recordings')) {",
 "        assert.equal(req.method,'GET');let kind='index',characters=0;",
 "        if (url.pathname.endsWith('/history-recordings')) {",
 "          indexCount++;assert.equal(url.searchParams.get('results'),'1');",
 "          const body=await result.clone().json();",
 "          assert.equal(body.data.result_version,1);",
 "          if(url.searchParams.has('from')){",
 "            assert.equal(url.searchParams.get('from'),'2019-02-01');",
 "            assert.equal(url.searchParams.get('to'),'2019-02-28');",
 "            assert.equal(body.data.items.length,1);",
 "            assert.equal(body.data.items[0].title,'合成叶片观察20190224');",
 "            kind='feb2019';",
 "          } else assert.equal(body.data.items.length,3);",
 "          assert.doesNotMatch(JSON.stringify(body),/transcript|ai_summary|最后一句|source_id/);",
 "        } else if (url.pathname.includes('/details/')) {",
 "          detailCount++;",
 "          const body=await result.clone().json();",
 "          characters=body.data.transcript.length;kind=characters>5000?'long':'ordinary';",
 "          assert.equal(body.data.transcript,kind==='long'?resultText:shortText);",
 "          assert.equal(body.data.ai_summary,kind==='long'?summaryText:'本次合成短文的摘要。');",
 "        } else if (url.pathname.includes('/audio/')) {",
 "          kind='audio';audioCount++;assert.equal(result.status,206);",
 "          const header=result.headers.get('Content-Range');",
 "          const [a,b]=header.slice(6).split('/')[0].split('-').map(Number);",
 "          const bytes=Buffer.from(await result.clone().arrayBuffer());",
 "          assert.ok(bytes.equals(sampleWav.subarray(a,b+1)));",
 "          characters=bytes.length;",
 "          res.setHeader('Content-Range',header);res.setHeader('Content-Length',String(bytes.length));res.setHeader('Accept-Ranges','bytes');",
 "        }",
 "        assert.equal(result.status,kind==='audio'?206:200);",
 "        res.once('finish',()=>appendFileSync(resolve(temp,'entry','response.ndjson'),JSON.stringify({kind,characters,status:result.status,requestAt,finishedAt:Date.now(),indexCount,detailCount,audioCount})+String.fromCharCode(10)));",
 "        await writeFile(resolve(temp,'history-count.json'),JSON.stringify({status:result.status,indexCount,detailCount,audioCount,bodyReads:calls.filter(c=>c==='read-result0'||c==='read-result1').length,ownerCheck:!!req.headers['x-diary-owner']}));",
 "      }"
].join('\n');
const target=source.replace('const types = {js:',seed+'\nconst resultText=result.transcription.transcript,summaryText=result.ai_summary;\nconst types = {js:')
  .replace("    const url = new URL(req.url,","    const requestAt=Date.now();const url = new URL(req.url,")
  .replace('      res.writeHead(result.status,',trace+'\n      res.writeHead(result.status,')
  .replace('} catch {res.writeHead(503).end();}',"} catch(e) {console.error('fixture status',e.name,e.code);res.writeHead(503).end();}");
if(!target.includes('const resultText=')||!target.includes('history-count.json'))throw Error('fixture insertion failed');
await writeFile('desktop/screenshots/history-live-fixture.mjs',target);
