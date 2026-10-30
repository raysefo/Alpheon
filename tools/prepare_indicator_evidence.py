"""Prepare bounded real-candle browser E2E with the actual Python indicator engine as oracle."""
import hashlib
import json
import sys
import urllib.parse
import urllib.request
from dataclasses import asdict
from datetime import datetime, timezone
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
import pandas as pd
from alpheon_core import StrategyConfig, calculate_indicators

OUT = ROOT / '.playwright-mcp/indicator-evidence'
OUT.mkdir(parents=True, exist_ok=True)
original = json.loads((ROOT/'.playwright-mcp/real-chart-evidence/snapshot.json').read_text(encoding='utf-8'))
case = original['cases'][0]
url = urllib.parse.urlparse(case['source']['url'])
query = urllib.parse.parse_qs(url.query)
query['startTime'] = [str(int(query['startTime'][0]) - 250 * 14400 * 1000)]
source_url = url._replace(query=urllib.parse.urlencode({k:v[0] for k,v in query.items()})).geturl()
raw_file = OUT/'klines.json'
source_file = OUT/'source.json'
if not raw_file.exists():
    with urllib.request.urlopen(source_url, timeout=20) as response:
        raw = response.read()
    raw_file.write_bytes(raw)
    source_file.write_text(json.dumps({'url':source_url,'sha256':hashlib.sha256(raw).hexdigest(),
                                      'fetchedAt':datetime.now(timezone.utc).isoformat()},indent=2),encoding='utf-8')
raw = raw_file.read_bytes()
source = json.loads(source_file.read_text(encoding='utf-8'))
assert source['sha256'] == hashlib.sha256(raw).hexdigest() and source['url'] == source_url
klines = json.loads(raw)
assert len(klines) == 330
candles = []
for i,k in enumerate(klines):
    assert k[0] == int(query['startTime'][0])+i*14400000 and k[6] == k[0]+14399999
    assert 0 < float(k[3]) <= min(float(k[1]),float(k[4])) <= max(float(k[1]),float(k[4])) <= float(k[2]) and float(k[5]) >= 0
    candles.append(dict(zip(['symbol','timestamp','open','high','low','close','volume'],
                           [case['symbol'],datetime.fromtimestamp(k[0]/1000,timezone.utc).isoformat(),*map(float,k[1:6])])))
frame = pd.DataFrame(candles)
# Independent pandas reference for classic seeded Wilder RSI (chart-only).
delta = frame.close.diff()
gain, loss = delta.clip(lower=0), -delta.clip(upper=0)
gain_seed = pd.concat([pd.Series([gain.iloc[1:15].mean()],index=[14]),gain.iloc[15:]])
loss_seed = pd.concat([pd.Series([loss.iloc[1:15].mean()],index=[14]),loss.iloc[15:]])
g, l = gain_seed.ewm(alpha=1/14,adjust=False).mean(), loss_seed.ewm(alpha=1/14,adjust=False).mean()
rsi = (100-100/(1+g/l)).where(l!=0,100).where((g!=0)|(l!=0),50).reindex(frame.index)
cases=[]
for n,(period,multiplier) in enumerate([(20,1.5),(7,2.4)]):
    config = StrategyConfig(atr_period=period,stop_atr_multiplier=multiplier)
    indicators = calculate_indicators(frame,config)
    indicators['rsi'] = rsi
    indicators['atrStopDistance'] = indicators.atr * multiplier
    expected = json.loads(indicators[['ema20','ema50','ema200','atr','rsi','atrStopDistance']].to_json(orient='records',double_precision=15))
    cases.append({**case,'id':str(n),'label':f'SOLUSDT · ATR {period} × {multiplier}', 'source':source,
                  'candles':candles,'entryIndex':310,'exitIndex':312,'strategyRun':{'config':json.dumps(asdict(config))},'expected':expected})
snapshot = {**original,'capturedAt':datetime.now(timezone.utc).isoformat(),'cases':cases,
            'oracle':'alpheon_core.calculate_indicators + independent seeded Wilder RSI reference',
            'engineSha256':hashlib.sha256((ROOT/'alpheon_core.py').read_bytes()).hexdigest()}
(OUT/'snapshot.json').write_text(json.dumps(snapshot,ensure_ascii=False,indent=2,allow_nan=False),encoding='utf-8')
print(json.dumps({'candles':len(candles),'cases':len(cases),'source':source,'oracle':snapshot['oracle']}))
