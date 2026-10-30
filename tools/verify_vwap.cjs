// Browser E2E: production Blazor chart, independent raw-trade Decimal oracle, explicit edge fixtures.
async page => {
 const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/vwap-evidence';
 const context=await page.context().browser().newContext({viewport:{width:1440,height:1200},timezoneId:'Europe/Istanbul'}),p=await context.newPage(),checks=[],errors=[];
 p.on('pageerror',e=>errors.push(e.message));
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
 const root=()=>p.locator('.market-chart-client'),vwap=()=>p.locator('.market-vwap'),state=()=>root().evaluate(e=>({...e.dataset}));let failure;
 const openTool=async panel=>{if(await p.locator('.market-controls').isHidden())await p.getByRole('button',{name:'Paneller',exact:true}).click();await p.getByLabel('Araç paneli',{exact:true}).selectOption(panel);};
 const toggle=async name=>{await openTool('panels');await p.getByRole('button',{name,exact:true}).click();await openTool('vwap');};
 try {
  await p.goto('http://127.0.0.1:5199/akis-dogrulama');await p.waitForFunction(()=>document.querySelector('.market-vwap')?.dataset.state==='ready');
  await openTool('vwap');
  const get=async path=>(await p.request.get('http://127.0.0.1:5199/'+path)).json();
  const reference=await get('vwap-evidence/reference'),snapshot=await get('flow-evidence/snapshot'),gap=await get('cvd-evidence/gap'),retry=await get('cvd-evidence/retry');
  check('default-AVWAP-price-overlay-no-extra-pane',(await state()).studyPanels==='4'&&(await state()).vwapCount==='63'&&(await vwap().locator('[data-vwap-readout]').innerText()).includes('Kısmi veri'));
  check('current-AVWAP-price-label-at-cutoff',(await state()).vwapLabelTime===(await state()).cutoff);
  const parity=await p.evaluate(reference=>{
   const r=document.querySelector('.market-chart-client'),mode=r.querySelector('[data-vwap-mode]'),anchor=r.querySelector('[data-vwap-anchor]'),slider=r.querySelector('[data-control=cursor]'),bad=[];let points=0;
   const set=(e,value,type='change')=>{e.value=String(value);e.dispatchEvent(new Event(type,{bubbles:true}));};r.querySelector('[data-command=replay]').click();
   for(const c of reference.cases){
    set(mode,c.anchor===0?'session':'anchor');if(c.anchor!==0)set(anchor,reference.times[c.anchor]);set(slider,c.cutoff,'input');
    const drawn=JSON.parse(r.dataset.vwapPoints).flat();
    if(drawn.length!==c.points.length)bad.push({anchor:c.anchor,cutoff:c.cutoff,count:drawn.length,expected:c.points.length});
    for(let i=0;i<drawn.length;i++){const expected=c.points[i];if(!expected||drawn[i].time!==expected.time||Math.abs(drawn[i].value-Number(expected.value))>1e-9)bad.push({c:[c.anchor,c.cutoff],i,actual:drawn[i],expected});points++;}
    if(drawn.some(row=>row.time>reference.times[c.cutoff]))bad.push('future-point');
   }
   return {cases:reference.cases.length,points,bad:bad.slice(0,8)};
  },reference);
  check('303-anchor-Replay-cases-6034-prices-match-Decimal',parity.bad.length===0,parity);
  await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();await p.getByLabel('AVWAP başlangıç türü').selectOption('session');
  const full=(await state()).vwapPoints;await p.getByLabel('Görünür mum',{exact:true}).selectOption('45');await p.getByRole('button',{name:'Daha eski mumları göster'}).click();check('pan-retains-anchor-and-values',(await state()).vwapPoints===full);
  const canvas=p.locator('.market-canvas'),pricePane=canvas.locator('tr').first();await pricePane.scrollIntoViewIfNeeded();let box=await pricePane.boundingBox();await p.mouse.move(box.x+box.width*.5,box.y+box.height*.5);await p.mouse.wheel(0,-350);await p.waitForTimeout(200);check('zoom-retains-anchor-and-values',(await state()).vwapPoints===full);
  await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();await p.getByLabel('Görünür mum',{exact:true}).selectOption('90');
  await p.getByRole('button',{name:'Grafikten başlangıç seç',exact:true}).click();await pricePane.scrollIntoViewIfNeeded();box=await pricePane.boundingBox();
  // Crosshair reports the actual candle at these native pointer coordinates before the click.
  const x=box.x+(box.width-100)*.48,y=box.y+box.height*.5;await p.mouse.move(x,y);
  const hover=await vwap().locator('[data-vwap-readout]').getAttribute('data-time');await p.mouse.click(x,y);
  check('native-price-click-selects-hovered-anchor',await vwap().getAttribute('data-anchor')===hover&&await vwap().getAttribute('data-mode')==='anchor'&&await vwap().getAttribute('data-picking')==='false',{hover,anchor:await vwap().getAttribute('data-anchor')});
  const picked=await vwap().getAttribute('data-anchor');await p.getByRole('button',{name:'Grafikten başlangıç seç',exact:true}).click();
  const volumePane=canvas.locator('tr').nth(2);await volumePane.scrollIntoViewIfNeeded();box=await volumePane.boundingBox();await p.mouse.click(box.x+(box.width-100)*.7,box.y+box.height*.5);
  check('lower-pane-click-cannot-set-anchor',await vwap().getAttribute('data-anchor')===picked&&await vwap().getAttribute('data-picking')==='true');
  await canvas.focus();await p.keyboard.press('Escape');check('Escape-cancels-pick-preserves-anchor',await vwap().getAttribute('data-picking')==='false'&&await vwap().getAttribute('data-anchor')===picked);
  await p.getByRole('button',{name:'Grafikten başlangıç seç',exact:true}).click();await p.getByRole('button',{name:'Replay',exact:true}).click();check('Replay-selection-cancels-AVWAP-pick',(await state()).replay==='selecting'&&await vwap().getAttribute('data-picking')==='false');
  await p.getByRole('button',{name:'Grafikten başlangıç seç',exact:true}).click();check('AVWAP-selection-cancels-Replay-selection',(await state()).replay==='off'&&await vwap().getAttribute('data-picking')==='true');await p.getByRole('button',{name:'Seçimi iptal et',exact:true}).click();
  await p.getByRole('button',{name:'Replay',exact:true}).click();await p.getByRole('slider').press('Home');
  await p.getByLabel('AVWAP başlangıç türü').selectOption('anchor');await p.getByLabel('AVWAP başlangıç mumu',{exact:true}).selectOption(String(reference.times[10]));
  check('future-anchor-empty-before-Replay-reaches-it',(await state()).vwapCount==='0'&&await vwap().getAttribute('data-state')==='empty'&&await vwap().locator('[data-vwap-readout]').getAttribute('data-value')==='');
  await p.getByRole('slider').fill('15');check('dropdown-anchor-includes-selected-candle',(await state()).vwapCount==='6'&&JSON.parse((await state()).vwapPoints)[0][0].time===reference.times[10]);
  check('complete-selected-prefix-not-partial',await vwap().locator('[data-vwap-readout]').getAttribute('data-partial')==='false');
  await p.locator('[data-command=step]').click();check('Replay-step-adds-one-AVWAP-point',(await state()).vwapCount==='7');
  await p.getByRole('button',{name:'Oynat',exact:true}).click();await p.waitForTimeout(1250);await p.getByRole('button',{name:'Duraklat',exact:true}).click();const paused=(await state()).vwapPoints;await p.waitForTimeout(1100);check('Replay-pause-keeps-AVWAP',paused===(await state()).vwapPoints);
  const before=await state();await toggle('Anchored VWAP');check('toggle-off-clears-price-overlay',await vwap().isHidden()&&(await state()).vwapCount==='0'&&(await state()).studyPanels===before.studyPanels);
  await toggle('Anchored VWAP');check('toggle-on-restores-anchor-and-prefix',(await state()).vwapPoints===before.vwapPoints&&(await state()).cutoff===before.cutoff);
  await toggle('CVD');check('AVWAP-independent-of-CVD-pane',(await state()).vwapPoints===before.vwapPoints);await toggle('CVD');
  await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();await p.getByLabel('AVWAP başlangıç türü').selectOption('session');
  for(const pane of [pricePane,volumePane]){
   await pane.scrollIntoViewIfNeeded();box=await pane.boundingBox();await p.mouse.move(box.x+(box.width-100)*.6,box.y+box.height*.5);
   const read=await root().evaluate(e=>{const o=e.querySelector('[data-vwap-readout]'),point=JSON.parse(e.dataset.vwapPoints).flat().find(p=>p.time===Number(o.dataset.time));return {actual:Number(o.dataset.value),expected:point?.value,time:o.dataset.time,cvdTime:e.querySelector('[data-cvd-readout]').dataset.time};});check('shared-crosshair-AVWAP-'+(pane===pricePane?'price':'volume'),read.expected!=null&&Math.abs(read.actual-read.expected)<1e-9&&read.time===read.cvdTime,read);
  }
  await p.getByLabel('AVWAP başlangıç türü').selectOption('anchor');await p.getByLabel('AVWAP başlangıç mumu',{exact:true}).selectOption(String(reference.times[7]));await p.mouse.move(1,1);
  const center=async locator=>{await locator.evaluate(e=>e.scrollIntoView({block:'center',behavior:'instant'}));await p.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))));};
  await center(vwap());await vwap().screenshot({path:out+'/vwap-controls-desktop.png'});await center(pricePane);await pricePane.screenshot({path:out+'/vwap-price-desktop.png'});
  const sizes=[];for(const width of [375,414,768,1024,1440]){
   await p.setViewportSize({width,height:1200});await vwap().scrollIntoViewIfNeeded();sizes.push(await vwap().evaluate(e=>({width:innerWidth,overflow:document.documentElement.scrollWidth-innerWidth,targets:[...e.querySelectorAll('button,select,summary')].filter(e=>e.getBoundingClientRect().height>0).map(e=>({w:e.getBoundingClientRect().width,h:e.getBoundingClientRect().height}))})));
   if(width===375){await center(vwap());await vwap().screenshot({path:out+'/vwap-controls-mobile.png'});await center(pricePane);await pricePane.screenshot({path:out+'/vwap-price-mobile.png'});}
  }
  check('five-widths-no-overflow-44px-targets',sizes.every(s=>s.overflow<=0&&s.targets.every(t=>t.w>=44&&t.h>=44)),sizes);
  await p.getByLabel('AVWAP başlangıç türü').focus();await p.keyboard.press('Tab');check('keyboard-anchor-focus-visible',await p.getByLabel('AVWAP başlangıç mumu',{exact:true}).evaluate(e=>document.activeElement===e&&getComputedStyle(e).outlineStyle!=='none'));
  const edges=await p.evaluate(async({snapshot,gap,retry})=>{
   const {create}=await import('/Components/MarketChart.razor.js'),host=document.createElement('div');host.style.width='900px';document.body.append(host);
   const toData=s=>({symbol:'SOLUSDT',asset:'USDT',candles:s.candles.map(c=>({...c,time:Date.parse(c.timestamp)/1000})),flow:s.flow.map(f=>({...f,time:Date.parse(f.timestamp)/1000})),trades:[],positions:[]});
   const base=toData(snapshot),widget=create(host,base),draw=()=>JSON.parse(host.dataset.vwapPoints),view=()=>({...host.querySelector('.market-vwap').dataset}),mode=host.querySelector('[data-vwap-mode]'),anchor=host.querySelector('[data-vwap-anchor]');
   // Known quantity/price fixtures: each has 2 base units, quotes 2*price.
   const custom=values=>({...base,candles:base.candles.slice(0,values.length).map(c=>({...c,volume:2})),flow:values.map((v,i)=>({time:base.candles[i].time,buyQuote:v*2,sellQuote:0,partial:false,discontinuous:false}))});
   widget.update(toData(gap));const serviceGap=draw(),gapLabel=host.dataset.vwapLabelTime;widget.update(toData(retry));const serviceRetry=draw();
   const after=toData(gap),last=after.candles.at(-1),at=last.time+5;after.candles.push({...last,time:at,volume:2});after.flow.push({time:at,buyQuote:24,sellQuote:0,partial:false,discontinuous:false});widget.update(after);const resume=draw();
   const broken=custom([10,20,99,88,30,40,50]);broken.flow[2].discontinuous=broken.flow[3].discontinuous=true;widget.update(broken);const split=draw();
   host.querySelector('[data-command=replay]').click();const slider=host.querySelector('[data-control=cursor]');slider.value='3';slider.dispatchEvent(new Event('input',{bubbles:true}));const gapRead={...host.querySelector('[data-vwap-readout]').dataset};host.querySelector('[data-command=reset]').click();
   const temporal=custom([10,20,30,40,50]);for(let i=2;i<5;i++){temporal.candles[i].time+=5;temporal.flow[i].time+=5;}widget.update(temporal);const timeGap=draw();
   const missing=custom([10,20,30,40,50]);missing.flow.splice(2,1);widget.update(missing);const missingFlow=draw();
   const legacy=custom([10,20,30,40,50]);legacy.flow.forEach(r=>delete r.discontinuous);legacy.flow[0].partial=legacy.flow[2].partial=legacy.flow[4].partial=true;widget.update(legacy);const legacyGap=draw();
   const endpoints=custom([10,20,30]);endpoints.flow[0].partial=endpoints.flow[2].partial=true;widget.update(endpoints);const partial={draw:draw(),read:{...host.querySelector('[data-vwap-readout]').dataset}};
   const zeros=custom([0,10,0,20]);zeros.candles[0].volume=zeros.candles[2].volume=0;widget.update(zeros);const zeroVolume=draw();
   const noVolume=custom([0,0,0]);noVolume.candles.forEach(c=>c.volume=0);widget.update(noVolume);const allZero={state:view().state,count:host.dataset.vwapCount};
   const bad=[];for(const mutate of [d=>d.flow[0].buyQuote=-1,d=>d.flow[0].sellQuote=NaN,d=>d.flow.push({...d.flow[0]}),d=>d.candles[0].volume=0,d=>d.flow[0].buyQuote=0]){const d=custom([10,20,30]);mutate(d);widget.update(d);bad.push({state:view().state,count:host.dataset.vwapCount});}
   widget.update(base);mode.value='session';mode.dispatchEvent(new Event('change',{bubbles:true}));host.querySelector('[data-command=replay]').click();slider.value='5';slider.dispatchEvent(new Event('input',{bubbles:true}));const prefix=draw();const future=structuredClone(base);future.flow.slice(6).forEach(r=>r.buyQuote+=9999);future.candles.slice(6).forEach(c=>c.volume+=1000);widget.update(future);const changedFuture=draw();
   host.querySelector('[data-command=reset]').click();widget.update(base);const old=draw().at(-1).at(-1).value,same=structuredClone(base);same.flow.at(-1).buyQuote+=100;same.candles.at(-1).volume+=1;widget.update(same);const updated=draw().at(-1).at(-1).value;widget.update(same);const repeated=draw().at(-1).at(-1).value;const expected=same.flow.reduce((s,r)=>s+r.buyQuote+r.sellQuote,0)/same.candles.reduce((s,c)=>s+c.volume,0);
   const dense={...base,candles:Array.from({length:67},(_,i)=>({...base.candles[0],time:base.candles[0].time+i*5,volume:1})),flow:Array.from({length:67},(_,i)=>({time:base.candles[0].time+i*5,buyQuote:100,sellQuote:0,partial:false,discontinuous:i%2===1}))};widget.update(dense);const limited={state:view().state,count:host.dataset.vwapCount};mode.value='anchor';mode.dispatchEvent(new Event('change',{bubbles:true}));anchor.value=String(dense.candles[60].time);anchor.dispatchEvent(new Event('change',{bubbles:true}));const recovered=view().state;
   widget.update({...base,symbol:'OTHER'});const symbolReset=view().mode==='session';widget.update({...base,candles:[],flow:[]});const empty={hidden:host.querySelector('.market-vwap').hidden,count:host.dataset.vwapCount};widget.dispose();const disposed=view().state;host.remove();
   return {serviceGap,gapLabel,serviceRetry,resume,split,gapRead,timeGap,missingFlow,legacyGap,partial,zeroVolume,allZero,bad,prefix,changedFuture,old,updated,repeated,expected,limited,recovered,symbolReset,empty,disposed};
  },{snapshot,gap,retry});
  const values=s=>JSON.stringify(s.map(a=>a.map(p=>p.value)));
  check('service-ID-gap-excludes-interrupted-buckets',edges.serviceGap.length===1&&edges.serviceGap[0].length===62);
  check('gap-at-cutoff-hides-stale-AVWAP-price-label',edges.gapLabel==='');
  check('service-reconnect-excludes-interrupted-buckets',edges.serviceRetry.length===1&&edges.serviceRetry[0].length===62);
  check('healthy-after-service-gap-new-average',edges.resume.length===2&&edges.resume[1][0].value===12);
  check('separate-price-series-do-not-bridge-gap',values(edges.split)==='[[10,15],[30,35,40]]');
  check('gap-crosshair-no-value',edges.gapRead.value==='');
  check('time-hole-new-average',values(edges.timeGap)==='[[10,15],[30,35,40]]');
  check('missing-flow-new-average',values(edges.missingFlow)==='[[10,15],[40,45]]');
  check('legacy-inner-partial-breaks-line',values(edges.legacyGap)==='[[10,15],[40,45]]');
  check('first-last-partial-kept-and-labelled',values(edges.partial.draw)==='[[10,15,20]]'&&edges.partial.read.partial==='true');
  check('zero-volume-start-and-carry',values(edges.zeroVolume)==='[[10,10,15]]');
  check('no-positive-volume-no-value',edges.allZero.count==='0'&&edges.allZero.state==='empty');
  check('invalid-quote-volume-duplicates-clear-line',edges.bad.every(b=>b.state==='invalid'&&b.count==='0'),edges.bad);
  check('future-quote-and-volume-cannot-change-past',JSON.stringify(edges.prefix)===JSON.stringify(edges.changedFuture)&&edges.prefix.flat().length===6);
  check('same-bar-replaced-once',edges.old!==edges.updated&&edges.updated===edges.repeated&&Math.abs(edges.updated-edges.expected)<1e-9);
  check('segment-limit-and-later-anchor-recovery',edges.limited.state==='limited'&&edges.limited.count==='0'&&edges.recovered==='ready');
  check('symbol-change-resets-anchor',edges.symbolReset);check('empty-data-clears-AVWAP',edges.empty.hidden&&edges.empty.count==='0');check('dispose-clears-AVWAP',edges.disposed==='disposed');check('no-browser-errors',errors.length===0,errors);
 }catch(e){failure=e.message;await p.screenshot({path:out+'/failure.png',fullPage:true}).catch(()=>{});}
 await context.close();return {passed:!failure,checks,errors,failure,boundary:'Production chart in local Blazor; genuine saved public trades and independent Decimal oracle; explicitly simulated interruptions and edge fixtures. No production or orders.'};
}
