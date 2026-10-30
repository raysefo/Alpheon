// Real MarketFlow page + service + durable JSONL, opt-in HTTP fixture host.
async page => {
 const context=await page.context().browser().newContext({viewport:{width:1440,height:1100},timezoneId:'Europe/Istanbul'}),p=await context.newPage(),checks=[],errors=[],out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/multi-symbol-evidence';
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};p.on('pageerror',e=>errors.push(e.message));let failure;
 try{
  await p.goto('http://127.0.0.1:5199/uygulama/akis');const select=p.getByLabel('Akış sembolü',{exact:true}),root=()=>p.locator('.market-chart-client');
  await select.waitFor();await p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true');check('three-explicit-symbols-in-real-page',JSON.stringify(await select.locator('option').evaluateAll(a=>a.map(x=>x.value)))===JSON.stringify(['BTCUSDT','ETHUSDT','SOLUSDT']));
  check('empty-flow-keeps-period-visible-and-unavailable-settings-disabled',await root().getByLabel('Grafik periyodu',{exact:true}).isVisible()&&await root().locator('[data-layout-panel]').evaluate(e=>['cvd','vwap'].every(v=>e.querySelector('[value='+v+']').disabled)));
  for(const [symbol,tick] of [['BTCUSDT',.1],['ETHUSDT',.01],['SOLUSDT',.001]]){
   await select.selectOption(symbol);await p.getByRole('button',{name:'Canlı kaydı başlat',exact:true}).click();await p.waitForFunction(()=>document.querySelector('[aria-label="Akış sembolü"]').disabled);
   check(symbol+'-selection-locked-during-capture',await select.isDisabled());
   await p.waitForFunction(symbol=>{const e=document.querySelector('.market-chart-client');return e?.dataset.sourceCandles==='72'&&e.querySelector('[data-field=symbol]')?.textContent.startsWith(symbol);},symbol);
   check(symbol+'-correct-symbol-and-source-count',await root().getAttribute('data-source-candles')==='72'&&(await p.locator('[data-testid=flow-status]').innerText()).includes('216 veri paketi'));
   const steps=await root().evaluate(e=>({fp:[...e.querySelector('[data-fp-step]').options].map(o=>Number(o.value)),vp:[...e.querySelector('[data-vp-step]').options].map(o=>Number(o.value)),tick:Number(e.querySelector('.market-footprint').dataset.tickSize),prices:[...e.querySelectorAll('.footprint-scroll tbody th')].map(n=>n.textContent)}));
   check(symbol+'-metadata-drives-both-price-step-controls',steps.tick===tick&&steps.fp.every((n,i)=>Math.abs(n-tick*[1,5,10,50][i])<1e-9)&&JSON.stringify(steps.fp)===JSON.stringify(steps.vp),steps);
   if(symbol==='SOLUSDT')check('sub-cent-price-labels-remain-distinct',new Set(steps.prices).size===steps.prices.length&&steps.prices.some(v=>/,\d{3}$/.test(v)));
   await p.getByRole('button',{name:'Durdur ve incele',exact:true}).click();await p.waitForFunction(()=>!document.querySelector('[aria-label="Akış sembolü"]').disabled);
   check(symbol+'-stopped-record-and-metadata-visible',(await p.locator('.flow-note').allTextContents()).some(t=>t.includes('İncelenen kayıt: '+symbol)));
   check(symbol+'-record-list-identifies-symbol',(await p.getByLabel('Kayıtlı oturum',{exact:true}).locator('option').allTextContents()).some(t=>t.startsWith(symbol)));
  }
  const record=await p.getByLabel('Kayıtlı oturum',{exact:true}).locator('option').evaluateAll(options=>options.find(o=>o.textContent.startsWith('BTCUSDT'))?.value);
  await p.getByLabel('Kayıtlı oturum',{exact:true}).selectOption(record);await p.getByRole('button',{name:'Oturumu aç',exact:true}).click();await p.waitForFunction(()=>document.querySelector('[aria-label="Akış sembolü"]').value==='BTCUSDT');
  check('loading-another-symbol-restores-chart-and-select',(await root().locator('[data-field=symbol]').innerText()).startsWith('BTCUSDT')&&await root().locator('[data-fp-step]').inputValue()==='0.1');
  await root().getByLabel('Grafik periyodu',{exact:true}).selectOption('60');await root().getByRole('button',{name:'Replay',exact:true}).click();await root().getByRole('slider').press('Home');
  check('selected-symbol-supports-source-cutoff-Replay',await root().getAttribute('data-timeframe')==='60'&&await root().getAttribute('data-replay')==='paused'&&Number(await root().getAttribute('data-source-cutoff'))===1700000010);
  await root().getByRole('button',{name:'Son verilere dön',exact:true}).click();await root().getByLabel('Grafik periyodu',{exact:true}).selectOption('5');
  const widths=[];for(const width of [375,414,768,1024,1440]){await p.setViewportSize({width,height:1100});widths.push(await p.locator('.flow-page').evaluate(e=>({width:innerWidth,overflow:document.documentElement.scrollWidth-innerWidth,targets:[...e.querySelectorAll('.flow-actions button,.flow-actions select,.flow-recordings button,.flow-recordings select')].filter(n=>n.getBoundingClientRect().height).map(n=>({w:n.getBoundingClientRect().width,h:n.getBoundingClientRect().height}))})));if(width===375)await p.screenshot({path:out+'/symbols-mobile.png'});}
  check('five-widths-no-overflow-and-touch-controls',widths.every(v=>v.overflow<=1&&v.targets.every(n=>n.w>=44&&n.h>=44)),widths);
  await p.evaluate(()=>scrollTo(0,0));await p.screenshot({path:out+'/symbols-desktop.png'});check('no-browser-errors',errors.length===0,errors);
 }catch(e){failure=e.message;await p.screenshot({path:out+'/ui-failure.png',fullPage:true}).catch(()=>{});}
 await context.close();return{passed:!failure,checks,errors,failure,boundary:'Actual production MarketFlow page and service over explicit synthetic HTTP fixtures, with real local JSONL. No real exchange/account/order/production acceptance.'};
}
