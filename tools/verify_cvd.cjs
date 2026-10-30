// E2E: actual production chart, independent Decimal oracle, full-service gap recordings.
async page => {
 const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/cvd-evidence';
 const context=await page.context().browser().newContext({viewport:{width:1440,height:1200},timezoneId:'Europe/Istanbul'}),p=await context.newPage(),checks=[],errors=[];
 p.on('pageerror',e=>errors.push(e.message));
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
 const root=()=>p.locator('.market-chart-client'),cvd=()=>p.locator('.market-cvd'),state=()=>root().evaluate(e=>({...e.dataset}));let failure;
 try {
  await p.goto('http://127.0.0.1:5199/akis-dogrulama');await p.waitForFunction(()=>document.querySelector('.market-cvd')?.dataset.state==='ready');
  const get=async path=>(await p.request.get('http://127.0.0.1:5199/'+path)).json();
  const reference=await get('cvd-evidence/reference'),snapshot=await get('flow-evidence/snapshot'),gap=await get('cvd-evidence/gap'),retry=await get('cvd-evidence/retry');
  check('default-CVD-separate-pane-and-partial-readout',(await state()).studyPanels==='4'&&(await state()).cvdCount==='63'&&(await cvd().locator('[data-cvd-readout]').innerText()).includes('Kısmi veri'));
  const parity=await p.evaluate(reference=>{
   const r=document.querySelector('.market-chart-client'),mode=r.querySelector('[data-cvd-mode]'),anchor=r.querySelector('[data-cvd-anchor]'),slider=r.querySelector('[data-control=cursor]'),bad=[];let points=0;
   const set=(e,value,type='change')=>{e.value=String(value);e.dispatchEvent(new Event(type,{bubbles:true}));};
   r.querySelector('[data-command=replay]').click();
   for(const c of reference.cases){
    set(mode,c.anchor===0?'session':'anchor');if(c.anchor!==0)set(anchor,reference.times[c.anchor]);set(slider,c.cutoff,'input');
    const drawn=JSON.parse(r.dataset.cvdPoints).flat();
    if(drawn.length!==c.points.length)bad.push({anchor:c.anchor,cutoff:c.cutoff,count:drawn.length,expected:c.points.length});
    for(let i=0;i<drawn.length;i++){const expected=c.points[i];if(!expected||drawn[i].time!==expected.time||Math.abs(drawn[i].value-Number(expected.value))>1e-6)bad.push({c:[c.anchor,c.cutoff],i,actual:drawn[i],expected});points++;}
    if(drawn.some(row=>row.time>reference.times[c.cutoff]))bad.push('future-point');
   }
   return {cases:reference.cases.length,points,bad:bad.slice(0,8)};
  },reference);
  check('303-Replay-anchor-cases-6034-values-match-Decimal',parity.bad.length===0,parity);
  await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();await p.getByLabel('CVD başlangıç türü').selectOption('session');
  const full=(await state()).cvdPoints;await p.getByLabel('Görünür mum',{exact:true}).selectOption('45');await p.getByRole('button',{name:'Daha eski mumları göster'}).click();
  check('pan-does-not-rebase-CVD',(await state()).cvdPoints===full);
  const canvas=p.locator('.market-canvas');await canvas.scrollIntoViewIfNeeded();let box=await canvas.boundingBox();await p.mouse.move(box.x+box.width*.5,box.y+box.height*.15);await p.mouse.wheel(0,-420);await p.waitForTimeout(200);
  check('zoom-does-not-rebase-CVD',(await state()).cvdPoints===full);
  await p.getByRole('button',{name:'Replay',exact:true}).click();await p.getByRole('slider').press('Home');
  check('Replay-only-three-CVD-points',(await state()).cvdCount==='3');
  await p.getByLabel('CVD başlangıç türü').selectOption('anchor');await p.getByLabel('CVD başlangıç mumu',{exact:true}).selectOption(String(reference.times[10]));
  check('anchor-after-Replay-has-no-value',(await state()).cvdCount==='0'&&await cvd().getAttribute('data-state')==='empty'&&await cvd().locator('[data-cvd-readout]').getAttribute('data-value')==='');
  await p.getByRole('slider').fill('15');check('anchored-CVD-starts-at-selected-candle',(await state()).cvdCount==='6'&&JSON.parse((await state()).cvdPoints)[0][0].time===reference.times[10]);
  check('complete-anchored-prefix-not-labelled-partial',await cvd().locator('[data-cvd-readout]').getAttribute('data-partial')==='false');
  await p.getByRole('button',{name:'Bir mum ilerle'}).click();check('Replay-step-CVD-sync',(await state()).cvdCount==='7'&&(await state()).cvdCutoff===(await state()).cutoff);
  await p.getByRole('button',{name:'Oynat',exact:true}).click();await p.waitForFunction(()=>Number(document.querySelector('.market-chart-client').dataset.cvdCount)>7);await p.getByRole('button',{name:'Duraklat',exact:true}).click();const paused=(await state()).cvdPoints;await p.waitForTimeout(1100);
  check('Replay-pause-keeps-CVD',paused===(await state()).cvdPoints);
  const beforeToggle=await state();await p.getByRole('button',{name:'CVD',exact:true}).click();check('CVD-toggle-clears-pane',await cvd().isHidden()&&(await state()).cvdCount==='0'&&(await state()).studyPanels==='3');
  await p.getByRole('button',{name:'CVD',exact:true}).click();check('CVD-toggle-restores-same-prefix',(await state()).cvdPoints===beforeToggle.cvdPoints&&(await state()).cutoff===beforeToggle.cutoff);
  const beforeFlow=(await state()).cvdPoints;await p.getByRole('button',{name:'Alış / Satış / Delta',exact:true}).click();check('CVD-independent-of-delta-toggle',(await state()).cvdPoints===beforeFlow);await p.getByRole('button',{name:'Alış / Satış / Delta',exact:true}).click();
  await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();await p.getByLabel('CVD başlangıç türü').selectOption('session');await p.getByLabel('Görünür mum',{exact:true}).selectOption('90');
  await canvas.scrollIntoViewIfNeeded();box=await canvas.boundingBox();
  for(const [name,y] of [['price',.15],['CVD',.94]]){
   await p.mouse.move(box.x+box.width*.5,box.y+box.height*y);
   const hovered=await root().evaluate(e=>{const read=e.querySelector('[data-cvd-readout]'),time=Number(read.dataset.time),row=JSON.parse(e.dataset.cvdPoints).flat().find(p=>p.time===time);return {time,value:Number(read.dataset.value),expected:row?.value,date:e.querySelector('[data-field=time]').textContent,expectedDate:new Date(time*1000).toLocaleString('tr-TR',{day:'2-digit',month:'2-digit',year:'numeric',hour:'2-digit',minute:'2-digit',second:'2-digit'})};});
   check(name+'-crosshair-shares-CVD-date-value',hovered.expected!=null&&Math.abs(hovered.value-hovered.expected)<1e-6&&hovered.date===hovered.expectedDate,hovered);
  }
  await p.mouse.move(1,1);await cvd().evaluate(e=>e.scrollIntoView({block:'center'}));await cvd().screenshot({path:out+'/cvd-controls-desktop.png'});await canvas.scrollIntoViewIfNeeded();await canvas.screenshot({path:out+'/cvd-chart-desktop.png'});
  await p.getByLabel('CVD başlangıç türü').selectOption('anchor');await p.getByLabel('CVD başlangıç mumu',{exact:true}).selectOption(String(reference.times[7]));const sizes=[];
  for(const width of [375,414,768,1024,1440]){
   await p.setViewportSize({width,height:1200});await cvd().scrollIntoViewIfNeeded();
   sizes.push(await cvd().evaluate(e=>({width:innerWidth,overflow:document.documentElement.scrollWidth-innerWidth,targets:[...e.querySelectorAll('select,summary')].filter(e=>e.getBoundingClientRect().height>0).map(e=>({w:e.getBoundingClientRect().width,h:e.getBoundingClientRect().height}))})));
   if(width===375){await cvd().evaluate(e=>e.scrollIntoView({block:'center'}));await cvd().screenshot({path:out+'/cvd-controls-mobile.png'});await canvas.scrollIntoViewIfNeeded();await canvas.screenshot({path:out+'/cvd-chart-mobile.png'});await canvas.evaluate(e=>{e.scrollIntoView({block:'end'});window.scrollBy(0,90);});const pane=await canvas.boundingBox();await p.screenshot({path:out+'/cvd-pane-mobile.png',clip:{x:pane.x,y:pane.y+pane.height*.82,width:pane.width,height:pane.height*.18}});}
  }
  check('five-widths-no-overflow-and-44px-controls',sizes.every(s=>s.overflow<=0&&s.targets.every(t=>t.w>=44&&t.h>=44)),sizes);
  await p.getByLabel('CVD başlangıç türü').focus();await p.keyboard.press('Tab');check('keyboard-anchor-focus-visible',await p.getByLabel('CVD başlangıç mumu',{exact:true}).evaluate(e=>document.activeElement===e&&getComputedStyle(e).outlineStyle!=='none'));
  const edges=await p.evaluate(async({snapshot,gap,retry})=>{
   const {create}=await import('/Components/MarketChart.razor.js'),host=document.createElement('div');host.style.width='900px';document.body.append(host);
   const toData=s=>({symbol:'SOLUSDT',asset:'USDT',candles:s.candles.map(c=>({...c,time:Date.parse(c.timestamp)/1000})),flow:s.flow.map(f=>({...f,time:Date.parse(f.timestamp)/1000})),trades:[],positions:[]});
   const base=toData(snapshot),widget=create(host,base),draw=()=>JSON.parse(host.dataset.cvdPoints),view=()=>({...host.querySelector('.market-cvd').dataset}),mode=host.querySelector('[data-cvd-mode]'),anchor=host.querySelector('[data-cvd-anchor]');
   const custom=deltas=>({ ...base,candles:base.candles.slice(0,deltas.length).map(c=>({...c})),flow:deltas.map((d,i)=>({time:base.candles[i].time,buyQuote:Math.max(0,d),sellQuote:Math.max(0,-d),partial:false,discontinuous:false})) });
   widget.update(toData(gap));const serviceGap={segments:draw().map(s=>s.length),count:Number(host.dataset.cvdCount)};
   widget.update(toData(retry));const serviceRetry={segments:draw().map(s=>s.length),count:Number(host.dataset.cvdCount)};
   const after=toData(gap),last=after.candles.at(-1),at=last.time+5;after.candles.push({...last,time:at});after.flow.push({time:at,buyQuote:5,sellQuote:0,partial:false,discontinuous:false});widget.update(after);const resume=draw();
   const broken=custom([10,-3,99,88,5,-2,4]);broken.flow[2].discontinuous=broken.flow[3].discontinuous=true;widget.update(broken);const split=draw();
   host.querySelector('[data-command=replay]').click();const slider=host.querySelector('[data-control=cursor]');slider.value='3';slider.dispatchEvent(new Event('input',{bubbles:true}));const missingRead={value:host.querySelector('[data-cvd-readout]').dataset.value,text:host.querySelector('[data-cvd-readout]').textContent};host.querySelector('[data-command=reset]').click();
   const temporal=custom([10,-3,5,-2,4]);for(let i=2;i<temporal.candles.length;i++){temporal.candles[i].time+=5;temporal.flow[i].time+=5;}widget.update(temporal);const timeGap=draw();
   const legacy=custom([10,-3,5,-2,4]);legacy.flow.forEach(r=>delete r.discontinuous);legacy.flow[0].partial=legacy.flow[2].partial=legacy.flow[4].partial=true;widget.update(legacy);const legacyGap=draw();
   const partial=custom([10,-3,5,-2,4]);partial.flow[0].partial=partial.flow[4].partial=true;widget.update(partial);const endpoints=draw();
   widget.update(custom([0,0,0]));const zeros=draw();
   const bad=[];for(const mutate of [d=>d.flow[0].buyQuote=-1,d=>d.flow[0].sellQuote=NaN,d=>d.flow.push({...d.flow[0]})]){const data=custom([10,-3,5]);mutate(data);widget.update(data);bad.push({state:view().state,count:host.dataset.cvdCount});}
   const missing=custom([10,-3,5,-2,4]);missing.flow.splice(2,1);widget.update(missing);const missingFlow=draw();
   widget.update(base);mode.value='session';mode.dispatchEvent(new Event('change',{bubbles:true}));host.querySelector('[data-command=replay]').click();slider.value='5';slider.dispatchEvent(new Event('input',{bubbles:true}));const prefix=draw();const future=structuredClone(base);future.flow.slice(6).forEach(r=>r.buyQuote+=9999);widget.update(future);const changedFuture=draw();
   host.querySelector('[data-command=reset]').click();widget.update(base);const old=draw().at(-1).at(-1).value;const same=structuredClone(base);same.flow.at(-1).buyQuote+=123;widget.update(same);const updated=draw().at(-1).at(-1).value;widget.update(same);const repeated=draw().at(-1).at(-1).value;
   const dense={...base,candles:Array.from({length:67},(_,i)=>({...base.candles[0],time:base.candles[0].time+i*5})),flow:Array.from({length:67},(_,i)=>({time:base.candles[0].time+i*5,buyQuote:1,sellQuote:0,partial:false,discontinuous:i%2===1}))};widget.update(dense);const limited={state:view().state,count:host.dataset.cvdCount};mode.value='anchor';mode.dispatchEvent(new Event('change',{bubbles:true}));anchor.value=String(dense.candles[60].time);anchor.dispatchEvent(new Event('change',{bubbles:true}));const recovered={state:view().state,count:host.dataset.cvdCount};
   widget.update({...base,symbol:'OTHER'});const symbolReset=view().mode==='session';widget.update({...base,candles:[],flow:[]});const empty={hidden:host.querySelector('.market-cvd').hidden,count:host.dataset.cvdCount};widget.dispose();const disposed=view().state;host.remove();
   return {serviceGap,serviceRetry,resume,split,missingRead,timeGap,legacyGap,endpoints,zeros,bad,missingFlow,prefix,changedFuture,old,updated,repeated,limited,recovered,symbolReset,empty,disposed};
  },{snapshot,gap,retry});
  check('service-ID-gap-buckets-not-drawn',edges.serviceGap.count===62&&edges.serviceGap.segments.length===1,edges.serviceGap);
  check('service-reconnect-buckets-not-drawn',edges.serviceRetry.count===62&&edges.serviceRetry.segments.length===1,edges.serviceRetry);
  check('healthy-mum-after-service-gap-resets-new-line',edges.resume.length===2&&edges.resume[1].length===1&&edges.resume[1][0].value===5);
  check('separate-chart-series-do-not-bridge-gap',JSON.stringify(edges.split.map(s=>s.map(p=>p.value)))==='[[10,7],[5,3,7]]');
  check('crosshair-readout-on-gap-empty',edges.missingRead.value===''&&edges.missingRead.text.includes('Kesintili'),edges.missingRead);
  check('time-hole-starts-new-segment',JSON.stringify(edges.timeGap.map(s=>s.map(p=>p.value)))==='[[10,7],[5,3,7]]');
  check('legacy-inner-partial-conservative-break',JSON.stringify(edges.legacyGap.map(s=>s.map(p=>p.value)))==='[[10,7],[-2,2]]');
  check('first-and-last-partial-never-spurious-reset',edges.endpoints.length===1&&edges.endpoints[0].length===5&&edges.endpoints[0].at(-1).value===14);
  check('zero-delta-is-valid-zero',edges.zeros.length===1&&edges.zeros[0].every(p=>p.value===0));
  check('invalid-or-duplicate-flow-clears-CVD',edges.bad.every(b=>b.state==='invalid'&&b.count==='0'),edges.bad);
  check('missing-flow-breaks-line',JSON.stringify(edges.missingFlow.map(s=>s.map(p=>p.value)))==='[[10,7],[-2,2]]');
  check('future-data-cannot-change-past-CVD',JSON.stringify(edges.prefix)===JSON.stringify(edges.changedFuture)&&edges.prefix.flat().length===6);
  check('same-bar-snapshot-counted-once',Math.abs(edges.updated-edges.old-123)<1e-6&&edges.updated===edges.repeated);
  check('segment-limit-explained-and-anchor-recovers',edges.limited.state==='limited'&&edges.limited.count==='0'&&edges.recovered.state==='ready',edges.limited);
  check('symbol-change-clears-anchor',edges.symbolReset);check('empty-data-clears-CVD',edges.empty.hidden&&edges.empty.count==='0');check('dispose-clears-CVD',edges.disposed==='disposed');
  check('no-browser-errors',errors.length===0,errors);
 }catch(e){failure=e.message;await p.screenshot({path:out+'/failure.png',fullPage:true}).catch(()=>{});}
 await context.close();return {passed:!failure,checks,errors,failure,boundary:'Production chart in Blazor with genuine saved public trades; full-service HTTP-fixture gap recordings and explicitly mutated edge cases. No production deployment or orders.'};
}
