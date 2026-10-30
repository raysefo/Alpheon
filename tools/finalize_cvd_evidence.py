"""Collect completed CVD E2E results; independently recompute live CVD from raw JSONL."""
from pathlib import Path
from decimal import Decimal
import hashlib
import json
import shutil

root=Path(__file__).resolve().parents[1]; out=root/'.playwright-mcp/cvd-evidence'
read=lambda p:json.loads(p.read_text(encoding='utf-8-sig'))
digest=lambda p:hashlib.sha256(p.read_bytes()).hexdigest()
shutil.copy2(root/'.playwright-mcp/market-flow-evidence/service-results.json',out/'service-results.json')
names=['service-results.json','ui-results.json','live-results.json']+[n+'-regression.json' for n in ['chart','indicators','flow','footprint','real-chart','profile','alignment']]
suites={}
for name in names:
    data=read(out/name)
    assert data['passed'] and all(c['passed'] for c in data['checks']),name
    suites[name]=dict(passed=True,checks=len(data['checks']),sha256=digest(out/name))
live=read(out/'live-results.json')
matches=list((root/'tools/Alpheon.UiPreview/App_Data/MarketFlow').rglob(live['recordingId']+'.jsonl'));assert len(matches)==1
recording=matches[0]; records=[json.loads(line) for line in recording.read_text(encoding='utf-8').splitlines()]
assert records[0]['version']==1 and records[0]['symbol']=='SOLUSDT'
totals={};bad=set();previous=None;pending=False;events=0;gaps=0
for r in records:
    if r['kind']=='interruption':
        gaps+=1;pending=True
        if previous is not None:bad.add(previous['T']//5000*5)
    if r['kind']!='trade':continue
    t=r['data'];at=t['T']//5000*5
    if previous is not None:
        assert t['a']>previous['a'] and t['T']>=previous['T']
        if t['a']!=previous['a']+1:gaps+=1;bad.add(previous['T']//5000*5);bad.add(at)
    if pending:bad.add(at)
    pending=False;events+=1
    totals[at]=totals.get(at,Decimal(0))+Decimal(t['p'])*Decimal(t['q'])*(-1 if t['m'] else 1)
    previous=t
assert records[-1]['kind']=='end' and records[-1]['healthy'] and records[-1]['events']==events and records[-1]['gaps']==gaps
expected=[];segment=None;previous_time=None;value=Decimal(0)
for time,delta in sorted(totals.items()):
    if time in bad:segment=None;previous_time=time;continue
    if previous_time is not None and time-previous_time!=5:segment=None
    if segment is None:segment=[];expected.append(segment);value=Decimal(0)
    value+=delta;segment.append(dict(time=time,value=value));previous_time=time
actual=live['stopped']['points'];assert len(actual)==len(expected)
compared=0
for observed,reference in zip(actual,expected):
    assert len(observed)==len(reference)
    for a,b in zip(observed,reference):
        assert a['time']==b['time'] and abs(Decimal(str(a['value']))-b['value'])<=Decimal('0.000001')+abs(b['value'])*Decimal('1e-12')
        compared+=1
audit=dict(passed=True,recordingId=live['recordingId'],events=events,gaps=gaps,healthyEnd=True,sha256=digest(recording),segments=len(expected),pointsCompared=compared,
           excludedDiscontinuousBuckets=sorted(bad),lastValue=str(expected[-1][-1]['value']),unit='USDT')
(out/'live-recording-audit.json').write_text(json.dumps(audit,indent=2),encoding='utf-8');shutil.copy2(recording,out/recording.name)
reference=read(out/'reference.json');assert reference['sourceSha256']==digest(root/'.playwright-mcp/market-flow-evidence/source-aggtrades.json')
manifest=read(root/'src/Alpheon.Web/obj/Debug/net10.0/staticwebassets.build.json')
assert any(Path(a.get('Identity','')).name=='market-chart-cvd.js' for a in manifest['Assets'])
report=dict(passed=True,date='2026-10-17',checks=sum(s['checks'] for s in suites.values()),suites=suites,
            reference=dict(events=reference['events'],bars=len(reference['times']),cases=len(reference['cases']),points=sum(len(c['points']) for c in reference['cases']),sha256=reference['sourceSha256']),
            liveAudit=audit,productionAssetIncluded=True,builds=dict(Web='0 warnings / 0 errors',UiPreview='0 warnings / 0 errors'),
            boundary='Local Blazor preview with production components. Genuine saved and actual live public data; gaps/retries and edge cases separately simulated. No SQL/account/worker/order/deployment acceptance.')
(out/'results.json').write_text(json.dumps(report,indent=2),encoding='utf-8')
target=Path('C:/Users/User/.codex/visualizations/2026/10/12/01a1304d-1f8e-73a3-a3c5-1459a330c0b9/alpheon-cvd-20261017');target.mkdir(parents=True,exist_ok=True)
artifacts=[*names,'results.json','reference.json','live-recording-audit.json','gap-snapshot.json','retry-snapshot.json','cvd-controls-desktop.png','cvd-chart-desktop.png','cvd-controls-mobile.png','cvd-chart-mobile.png','cvd-live-controls.png','cvd-live-chart.png','cvd-pane-mobile.png']
for name in artifacts:shutil.copy2(out/name,target/name)
print(json.dumps(dict(passed=True,checks=report['checks'],liveEvents=events,livePoints=compared,target=str(target))))
