// Full production chart E2E. Genuine saved trades + independent Decimal oracle; edge data explicitly simulated.
async page => {
 const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/imbalance-evidence';
 const context=await page.context().browser().newContext({viewport:{width:1440,height:1200},timezoneId:'Europe/Istanbul'}),p=await context.newPage(),checks=[],errors=[];
 p.on('pageerror',e=>errors.push(e.message));
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
 const fp=()=>p.locator('.market-footprint'),root=()=>p.locator('.market-chart-client');let failure;
 try {
  await p.goto('http://127.0.0.1:5199/akis-dogrulama');await p.waitForFunction(()=>document.querySelector('.market-footprint')?.dataset.state==='ready');
  const get=async path=>(await p.request.get('http://127.0.0.1:5199/'+path)).json(),reference=await get('imbalance-evidence/reference'),snapshot=await get('flow-evidence/snapshot');
  check('default-3x-control-and-diagonal-method',await p.getByLabel('Footprint dengesizlik eşiği').inputValue()==='3'&&(await fp().locator('.footprint-method').innerText()).includes('Dengesizlik'));
  const parity=await p.evaluate(reference=>{
   const root=document.querySelector('.market-chart-client'),fp=root.querySelector('.market-footprint'),threshold=fp.querySelector('[data-fp-imbalance]'),step=fp.querySelector('[data-fp-step]'),slider=root.querySelector('[data-control=cursor]');
   const set=(e,value,type='change')=>{e.value=String(value);e.dispatchEvent(new Event(type,{bubbles:true}));};
   let sides=0,marked=0,stacked=0,rows=0;const bad=[];root.querySelector('[data-command=replay]').click();
   for(const c of reference.cases){
    set(step,c.step);set(threshold,c.threshold);
    for(let index=2;index<reference.times.length;index++){
     set(slider,index,'input');const selected=index===2?c.rows.slice(0,3):[c.rows[index]];
     if([...fp.querySelectorAll('[data-imbalance=true]')].some(e=>Number(e.closest('[data-fp-cell]').dataset.fpTime)>reference.times[index]))bad.push('future-mark');
     for(const row of selected){
      rows++;const expected=new Map(row.levels.map(l=>[l.key,l]));
      for(const cell of fp.querySelectorAll(`[data-fp-cell][data-fp-time="${row.time}"]`)){
       const l=expected.get(Number(cell.dataset.fpPrice));
       for(const span of cell.querySelectorAll('[data-fp-side]')){
        const side=span.dataset.fpSide,r=l?.comparison[side],flag=span.dataset.imbalance==='true',stack=Number(span.dataset.stacked);
        if(flag!==!!r?.marked||stack!==(r?.stack||0))bad.push({case:[c.step,c.threshold],time:row.time,key:cell.dataset.fpPrice,side,flag,stack,expected:r});
        if(r?.ratio!=null&&Math.abs(Number(span.dataset.ratio)-Number(r.ratio))>1e-9*Math.max(1,Number(r.ratio)))bad.push('ratio');
        if((r?.ratio==null)&&span.dataset.ratio!=='')bad.push('undefined-ratio');
        if(Math.abs(Number(cell.dataset[side])-Number(l?.[side]||0))>1e-6)bad.push('amount');
        sides++;marked+=flag?1:0;stacked+=stack?1:0;
       }
      }
     }
    }
   }
   return {cases:reference.cases.length,rows,sides,marked,stacked,bad:bad.slice(0,8)};
  },reference);
  check('eight-real-trade-matrices-504-bars-match-Decimal',parity.bad.length===0&&parity.marked===310&&parity.stacked===14,parity);
  const selectedCase=reference.cases.find(c=>c.step==='0.01'&&c.threshold==='3'),stackRow=selectedCase.rows.find(r=>r.levels.some(l=>Object.values(l.comparison).some(v=>v.stack>=3))),stackIndex=reference.times.indexOf(stackRow.time);
  await p.getByLabel('Footprint fiyat adımı').selectOption('0.01');await p.getByLabel('Footprint dengesizlik eşiği').selectOption('3');await p.getByRole('slider').fill(String(stackIndex));
  check('genuine-trade-stacked-badge-visible',await fp().locator('.fp-stacked').count()>=3);
  const before=await fp().locator('tfoot').innerText();await p.getByLabel('Footprint dengesizlik eşiği').selectOption('off');check('off-clears-badges-preserves-totals',await fp().locator('.fp-imbalance').count()===0&&await fp().locator('tfoot').innerText()===before);
  await p.getByLabel('Footprint dengesizlik eşiği').selectOption('4');check('4x-preserves-totals',await fp().locator('tfoot').innerText()===before);await p.getByLabel('Footprint dengesizlik eşiği').selectOption('3');
  const markedCell=fp().locator('[data-fp-cell]:has(.fp-stacked)').last();await markedCell.hover();const detail=await fp().locator('[data-fp-detail]').innerText();
  check('hover-shows-numerator-denominator-price-ratio-stack',detail.includes('karşılaştırması:')&&detail.includes('USDT /')&&detail.includes('×')&&detail.includes('bitişik seviye'),detail);
  await markedCell.click();check('click-touch-shows-same-explanation',await fp().locator('[data-fp-detail]').innerText()===detail);
  await markedCell.focus();check('keyboard-shares-explanation-and-outer-outline',await fp().locator('[data-fp-detail]').innerText()===detail&&await markedCell.evaluate(e=>getComputedStyle(e.parentElement).outlineStyle!=='none'));
  await p.locator('[data-command=step]').click();check('Replay-advances-cutoff-no-future-badges',await fp().getAttribute('data-cutoff')===await root().getAttribute('data-cutoff'));
  await p.getByRole('button',{name:'Oynat',exact:true}).click();await p.waitForTimeout(1250);await p.getByRole('button',{name:'Duraklat',exact:true}).click();const paused=await fp().getAttribute('data-cutoff');await p.waitForTimeout(1100);check('Replay-pause-stops-imbalance-cutoff',await fp().getAttribute('data-cutoff')===paused);
  await p.getByRole('slider').fill(String(stackIndex));await p.getByLabel('Footprint sütun sayısı').selectOption('4');
  const center=async()=>{await fp().evaluate(e=>{e.scrollIntoView({block:'center',behavior:'instant'});const s=e.querySelector('.footprint-scroll');s.scrollLeft=s.scrollWidth;s.scrollTop=0;const tag=e.querySelector('.fp-stacked');if(tag)s.scrollTop+=tag.getBoundingClientRect().top-s.getBoundingClientRect().top-150;});await p.evaluate(()=>new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))));};
  await center();await p.mouse.move(1,1);await fp().screenshot({path:out+'/imbalance-desktop.png'});
  const sizes=[];for(const width of [375,414,768,1024,1440]){
   await p.setViewportSize({width,height:1800});await center();sizes.push(await fp().evaluate(e=>({width:innerWidth,overflow:document.documentElement.scrollWidth-innerWidth,internal:e.querySelector('.footprint-scroll').scrollWidth>e.querySelector('.footprint-scroll').clientWidth,badgesFit:[...e.querySelectorAll('.fp-imbalance-tag')].every(b=>b.scrollWidth<=b.clientWidth),targets:[...e.querySelectorAll('select,button,summary')].filter(e=>e.getBoundingClientRect().height>0).map(e=>({width:e.getBoundingClientRect().width,height:e.getBoundingClientRect().height}))})));
   if(width===375)await fp().screenshot({path:out+'/imbalance-mobile.png'});
  }
  check('five-widths-internal-scroll-44px-targets',sizes.every(s=>s.overflow<=0&&s.targets.every(t=>t.width>=44&&t.height>=44))&&sizes[0].internal,sizes);
  check('badges-fit-both-sides-at-five-widths',sizes.every(s=>s.badgesFit));
  await p.getByLabel('Footprint dengesizlik eşiği').focus();check('threshold-keyboard-focus-visible',await p.getByLabel('Footprint dengesizlik eşiği').evaluate(e=>getComputedStyle(e).outlineStyle!=='none'));
  await fp().getByText('Dengesizlik nasıl hesaplanır?',{exact:true}).click();check('method-explains-cross-prices-and-USDT',await fp().locator('details').getAttribute('open')!==null&&(await fp().locator('details').innerText()).includes('satış(p−adım)'));
  const edges=await p.evaluate(async snapshot=>{
   const {create}=await import('/Components/MarketChart.razor.js'),host=document.createElement('div');host.style.width='900px';document.body.append(host);
   const base={symbol:'SOLUSDT',asset:'USDT',candles:snapshot.candles.map(c=>({...c,time:Date.parse(c.timestamp)/1000})),flow:snapshot.flow.map(f=>({...f,time:Date.parse(f.timestamp)/1000})),trades:[],positions:[]},widget=create(host,base),fp=host.querySelector('.market-footprint'),threshold=fp.querySelector('[data-fp-imbalance]'),step=fp.querySelector('[data-fp-step]');
   const make=(values,flags={})=>({...base,candles:base.candles.slice(0,3).map(c=>({...c})),flow:base.flow.slice(0,3).map(r=>({time:r.time,buyQuote:values.reduce((s,v)=>s+v[1],0),sellQuote:values.reduce((s,v)=>s+v[2],0),partial:false,discontinuous:false,levels:values.map(v=>({price:v[0],buyQuote:v[1],sellQuote:v[2]})),...flags}))});
   const set=(el,value)=>{el.value=String(value);el.dispatchEvent(new Event('change',{bubbles:true}));};
   const lastTime=base.candles[2].time,read=()=>[...fp.querySelectorAll(`[data-fp-cell][data-fp-time="${lastTime}"]`)].flatMap(c=>[...c.querySelectorAll('[data-fp-side]')].map(s=>({key:Number(c.dataset.fpPrice),side:s.dataset.fpSide,marked:s.dataset.imbalance==='true',stack:Number(s.dataset.stacked),ratio:s.dataset.ratio,opposite:s.dataset.opposite}))),values=[100,100.01,100.02,100.03].map(p=>[p,40,10]);
   const diagonal=make([[100,10,2],[100.01,6,30],[100.02,120,4]]);widget.update(diagonal);const at3=read();set(threshold,'4');const at4=read();set(threshold,'3');
   widget.update(make(values));const buyStack=read();widget.update(make(values.slice(0,3)));const twoLevels=read();
   widget.update(make([[100,1,9],[100.01,3,12],[100.02,4,15],[100.03,5,1]]));const sellStack=read();
   widget.update(make([100,100.01,100.02,100.03,100.04].map(p=>[p,40,10])));const fourLevels=read();
   widget.update(make([[100,40,10],[100.01,40,10],[100.02,20,10],[100.03,40,10],[100.04,40,10]]));const brokenRun=read();
   widget.update(make([[100,40,10],[100.01,40,10],[100.03,40,10],[100.04,40,10],[100.05,40,10]]));const priceGap=read();
   widget.update(make([[100,1,1],[100.01,10,10],[100.02,1,1]]));const both=read();
   widget.update(make([[100,1,0],[100.01,40,10],[100.02,40,10]]));const zero=read();const zeroCell=fp.querySelector(`[data-fp-time="${lastTime}"][data-fp-price="10001"][data-fp-cell]`);zeroCell.click();const zeroDetail=fp.querySelector('[data-fp-detail]').textContent;
   const partial=[];for(const flags of [{partial:true},{discontinuous:true}]){widget.update(make(values,flags));partial.push({rows:read(),header:fp.querySelector(`thead [data-fp-time="${lastTime}"]`).textContent});}
   widget.update(make(values));const beforeGroup=read().filter(v=>v.marked).length;set(step,'0.05');const afterGroup=read();set(step,'0.01');
   const near=make([[100,1,10],[100.01,29.99999,10],[100.02,30,10]]);widget.update(near);const boundary=read();
   widget.update(make(values));const same=make(values);same.flow[2].levels[1].buyQuote=5;same.flow[2].buyQuote-=35;widget.update(same);const changed=read();widget.update(same);const repeated=read();
   const cell=fp.querySelector(`[data-fp-cell][data-fp-time="${lastTime}"]`);cell.focus();const focused={time:cell.dataset.fpTime,key:cell.dataset.fpPrice};widget.update(same);const focusKept=document.activeElement?.dataset.fpTime===focused.time&&document.activeElement?.dataset.fpPrice===focused.key;
   widget.update(base);host.querySelector('[data-command=replay]').click();const slider=host.querySelector('[data-control=cursor]');slider.value='5';slider.dispatchEvent(new Event('input',{bubbles:true}));const beforeFuture=fp.querySelector('tbody').innerHTML,future=structuredClone(base);future.flow.slice(6).forEach(r=>{r.buyQuote+=100;r.levels[0].buyQuote+=100;});widget.update(future);const futureSame=fp.querySelector('tbody').innerHTML===beforeFuture;host.querySelector('[data-command=reset]').click();
   const duplicate=make(values);duplicate.flow.push({...duplicate.flow[0]});widget.update(duplicate);const invalidDuplicate={state:fp.dataset.state,count:fp.dataset.imbalanceCount};
   const bad=make(values);bad.flow[2].levels[0].buyQuote=-1;widget.update(bad);const invalid={state:fp.dataset.state,count:fp.dataset.imbalanceCount};
   widget.update(make(values));set(threshold,'off');const disabled=read();widget.update({...base,candles:[],flow:[]});const empty={hidden:fp.hidden,count:fp.dataset.imbalanceCount};widget.dispose();const disposed=fp.querySelectorAll('.fp-imbalance').length;host.remove();
   return {at3,at4,buyStack,twoLevels,sellStack,fourLevels,brokenRun,priceGap,both,zero,zeroDetail,partial,beforeGroup,afterGroup,boundary,changed,repeated,focusKept,futureSame,invalidDuplicate,invalid,disabled,empty,disposed};
  },snapshot);
  const find=(rows,key,side)=>rows.find(r=>r.key===key&&r.side===side),marks=rows=>rows.filter(r=>r.marked),stacks=rows=>rows.filter(r=>r.stack);
  check('diagonal-not-same-row-and-inclusive-3x',find(edges.at3,10001,'buy').marked&&find(edges.at3,10001,'buy').ratio==='3'&&!find(edges.at3,10001,'sell').marked,edges.at3);
  check('inclusive-4x-excludes-3x',!find(edges.at4,10001,'buy').marked&&find(edges.at4,10002,'buy').marked&&find(edges.at4,10002,'buy').ratio==='4');
  check('three-adjacent-buy-levels-all-stacked',stacks(edges.buyStack).length===3&&stacks(edges.buyStack).every(r=>r.side==='buy'&&r.stack===3));
  check('three-adjacent-sell-levels-all-stacked',stacks(edges.sellStack).length===3&&stacks(edges.sellStack).every(r=>r.side==='sell'&&r.stack===3));
  check('longer-run-marks-all-four',stacks(edges.fourLevels).length===4&&stacks(edges.fourLevels).every(r=>r.stack===4));
  check('two-levels-never-stacked',marks(edges.twoLevels).length===2&&stacks(edges.twoLevels).length===0);
  check('below-threshold-breaks-stack',marks(edges.brokenRun).length===3&&stacks(edges.brokenRun).length===0);
  check('missing-price-group-breaks-stack',stacks(edges.priceGap).length===0&&!find(edges.priceGap,10003,'buy').marked);
  check('both-sides-compared-independently',find(edges.both,10001,'buy').marked&&find(edges.both,10001,'sell').marked);
  check('zero-denominator-no-infinity-or-mark',!find(edges.zero,10001,'buy').marked&&find(edges.zero,10001,'buy').ratio===''&&edges.zeroDetail.includes('Karşı tutar sıfır'));
  check('partial-discontinuous-no-marks-explained',edges.partial.every(p=>marks(p.rows).length===0&&p.header.includes('∗')));
  check('group-step-recomputes-from-aggregated-volumes',edges.beforeGroup===3&&marks(edges.afterGroup).length===0);
  check('below-3x-does-not-round-into-signal',!find(edges.boundary,10001,'buy').marked&&find(edges.boundary,10002,'buy').marked);
  check('same-bar-removes-stale-marks-no-double-count',!find(edges.changed,10001,'buy').marked&&JSON.stringify(edges.changed)===JSON.stringify(edges.repeated));
  check('snapshot-preserves-keyboard-cell-focus',edges.focusKept);check('future-volume-cannot-change-past-flags',edges.futureSame);
  check('duplicate-time-clears-stale-flags',edges.invalidDuplicate.state==='invalid'&&edges.invalidDuplicate.count==='0');
  check('invalid-level-clears-stale-flags',edges.invalid.state==='invalid'&&edges.invalid.count==='0');
  check('off-empty-dispose-clear-flags',marks(edges.disabled).length===0&&edges.empty.hidden&&edges.empty.count==='0'&&edges.disposed===0);
  check('no-browser-errors',errors.length===0,errors);
 }catch(e){failure=e.message;await p.screenshot({path:out+'/failure.png',fullPage:true}).catch(()=>{});}
 await context.close();return {passed:!failure,checks,errors,failure,boundary:'Local Blazor production chart with saved genuine public trades and independent Decimal oracle; edge inputs explicitly simulated. No live capture, exchange account, orders or deployment.'};
}
