#!/usr/bin/env python3
"""Read-only verification of adopted immutable bytes, on any platform."""
import hashlib, json, pathlib, re, sys
root = pathlib.Path(__file__).resolve().parent.parent
if len(sys.argv) != 2 or not re.fullmatch('[a-f0-9]{64}', sys.argv[1]):
    raise SystemExit('Usage: verify-shared-bundle.py <explicit reviewed source-manifest sha256>')
pin = sys.argv[1]
def read(p):
    for parent in [p, *p.parents]:
        if parent.is_symlink(): raise SystemExit('Linked path rejected: '+str(parent))
    if p.stat().st_nlink != 1: raise SystemExit('Hardlink rejected: '+str(p))
    return p.read_bytes()
def unique(pairs):
    result={}
    for k,v in pairs:
        if k in result: raise SystemExit('Duplicate manifest member: '+k)
        result[k]=v
    return result
def require(condition, message):
    if not condition: raise SystemExit(message)
bundle=root/'bundle'
source=read(bundle/'source-build-manifest.json')
require(hashlib.sha256(source).hexdigest()==pin, 'Source manifest pin differs')
m=json.loads(source, object_pairs_hook=unique)
require(m['networkTransportIncluded'] is False, 'Unexpected network transport')
shell=m['originalShell']
require(isinstance(shell,str) and re.fullmatch('[a-f0-9]{64}',shell), 'Invalid source shell')
expected=dict(m['unchangedAssets']); expected['app.js']=m['scriptSha256']
host=json.loads(read(bundle/'host-assets.manifest.json'), object_pairs_hook=unique)
require(host['schemaVersion']==1 and host['entryPoint']=='index.html', 'Invalid host manifest')
require(host['bundleId']=='original-ui-'+pin[:20], 'Host bundle ID differs')
require({a['path'] for a in host['assets']}==set(expected) and len(host['assets'])==len(expected)==13, 'Host asset list differs')
require({p.name for p in (bundle/'site').iterdir()}==set(expected), 'Bundle files differ from manifest')
for a in host['assets']:
    value=read(bundle/'site'/a['path'])
    require(len(value)==a['size'] and hashlib.sha256(value).hexdigest()==a['sha256']==expected[a['path']], 'Asset digest differs: '+a['path'])
    if a['path']=='index.html':
        require(f'<meta name="haoduoyu-shell-version" content="{shell}">'.encode() in value, 'Shared index shell differs from reviewed manifest')
require(json.loads(read(bundle/'provenance.json'))['sourceManifestSha256']==pin, 'Provenance pin differs')
print('PASS 13 shared assets byte-exact, source pin and embedded-host input match:',host['bundleId'])
print('Lifecycle implementation semantics and actual Windows execution require separate tests; this verifies only bytes.')
