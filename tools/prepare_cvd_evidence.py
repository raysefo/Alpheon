"""Independent Decimal CVD over the already saved genuine public aggTrade response."""
from pathlib import Path
from decimal import Decimal
import hashlib
import json

root=Path(__file__).resolve().parents[1]
source=root/'.playwright-mcp/market-flow-evidence/source-aggtrades.json'
meta=json.loads(source.with_name('source.json').read_text(encoding='utf-8'))
assert hashlib.sha256(source.read_bytes()).hexdigest()==meta['sha256']
trades=json.loads(source.read_bytes()); totals={}
for t in trades:
    at=t['T']//5000*5
    totals[at]=totals.get(at,Decimal(0))+Decimal(t['p'])*Decimal(t['q'])*(-1 if t['m'] else 1)
times=sorted(totals)
ranges={(a,len(times)-1) for a in range(len(times))}|{(a,i) for a in [0,7,30,len(times)-1] for i in range(2,len(times))}
cases=[]
for anchor,cutoff in sorted(ranges):
    cumulative=Decimal(0);points=[]
    for i in range(anchor,cutoff+1):
        cumulative+=totals[times[i]]
        points.append(dict(time=times[i],value=str(cumulative)))
    cases.append(dict(anchor=anchor,cutoff=cutoff,points=points))
out=root/'.playwright-mcp/cvd-evidence';out.mkdir(parents=True,exist_ok=True)
(out/'reference.json').write_text(json.dumps(dict(sourceSha256=meta['sha256'],events=len(trades),times=times,cases=cases),indent=2),encoding='utf-8')
print(json.dumps(dict(events=len(trades),bars=len(times),cases=len(cases),points=sum(len(c['points']) for c in cases))))
