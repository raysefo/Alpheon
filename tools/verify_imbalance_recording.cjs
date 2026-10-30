// Read-only production flow page: open an existing real recording; never start public polling.
async page => {
 const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/imbalance-evidence';
 const context=await page.context().browser().newContext({viewport:{width:1440,height:1200},timezoneId:'Europe/Istanbul'}),p=await context.newPage(),checks=[],errors=[];
 p.on('pageerror',e=>errors.push(e.message));
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
 const ready=()=>p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true'),fp=()=>p.locator('.market-footprint');
 const capture=()=>fp().evaluate(e=>({threshold:e.dataset.imbalance,cutoff:e.dataset.cutoff,times:JSON.parse(e.dataset.visibleTimes),cells:[...e.querySelectorAll('[data-fp-cell]')].map(c=>({time:c.dataset.fpTime,key:c.dataset.fpPrice,buy:c.dataset.buy,sell:c.dataset.sell,partial:c.dataset.partial,discontinuous:c.dataset.discontinuous,sides:[...c.querySelectorAll('[data-fp-side]')].map(s=>({...s.dataset}))}))}));
 let failure,recordingId,first;
 try {
  await p.goto('http://127.0.0.1:5199/uygulama/akis');await ready();check('fresh-flow-page-has-no-stale-footprint',await fp().isHidden());
  recordingId=(await p.getByLabel('Kayıtlı oturum').locator('option').evaluateAll(es=>es.map(e=>e.value).filter(Boolean)))[0];check('saved-session-available',!!recordingId);
  const open=async()=>{await p.getByLabel('Kayıtlı oturum').selectOption(recordingId);await p.getByRole('button',{name:'Oturumu aç',exact:true}).click();await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='recorded'&&document.querySelector('.market-footprint')?.dataset.state==='ready');};
  await open();first=await capture();check('recorded-raw-trades-produce-imbalance-cells',first.threshold==='3'&&first.cells.length>0);
  await p.goto('about:blank');await p.goto('http://127.0.0.1:5199/uygulama/akis');await ready();await open();const reopened=await capture();check('new-circuit-reopens-identical-amounts-ratios-flags',JSON.stringify(first)===JSON.stringify(reopened),{recordingId,cells:first.cells.length});
  await p.getByLabel('Footprint dengesizlik eşiği').selectOption('off');check('off-in-real-page-clears-flags',await fp().getAttribute('data-imbalance-count')==='0'&&await fp().getAttribute('data-stacked-count')==='0');await p.getByLabel('Footprint dengesizlik eşiği').selectOption('3');check('on-restores-identical-recorded-matrix',JSON.stringify(await capture())===JSON.stringify(first));
  await p.getByRole('button',{name:'Replay',exact:true}).click();await p.getByRole('slider').press('Home');const replay=await capture();check('real-page-Replay-only-three-buckets',replay.times.length===3&&String(replay.cutoff)===await p.locator('.market-chart-client').getAttribute('data-cutoff')&&replay.cells.filter(c=>c.partial==='true'||c.discontinuous==='true').every(c=>c.sides.every(s=>s.imbalance==='false')));
  check('no-browser-errors',errors.length===0,errors);
 }catch(e){failure=e.message;await p.screenshot({path:out+'/recording-failure.png',fullPage:true}).catch(()=>{});}
 await context.close();return {passed:!failure,checks,errors,failure,recordingId,first,boundary:'Production flow page in local Blazor, existing actual public-trade JSONL recording, fresh circuit reopen. Read-only: no live capture, network polling, accounts or orders.'};
}
