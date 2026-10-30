// Real signed-in Chrome context; public market reads and local journals only.
async page => {
 const out='C:/Users/User/.codex/visualizations/2026/10/28/01a183d4-f13b-7b70-9f1e-a7df940967fc/flow-start-20261029';
 const context=page.context(),checks=[],runs=[],errors=[];let failure,p;
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
 try {
  for(const symbol of ['SOLUSDT','BTCUSDT','ETHUSDT']){
   if(p)await p.close();p=await context.newPage();await p.setViewportSize({width:1440,height:1100});p.on('pageerror',error=>errors.push(error.message));
   await p.goto('http://127.0.0.1:5210/uygulama/akis');
   await p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true');
   check(symbol+'-signed-in-updated-page',new URL(p.url()).pathname==='/uygulama/akis'&&await p.getByTestId('flow-start').count()===1);
   const picker=p.getByLabel('Kayıtlı oturum',{exact:true}),before=await picker.locator('option').evaluateAll(options=>options.map(x=>x.value).filter(Boolean));
   await p.getByLabel('Akış sembolü',{exact:true}).selectOption(symbol);const started=Date.now();await p.getByTestId('flow-start').click();
   await p.waitForFunction(()=>{const state=document.querySelector('[data-testid=flow-status]')?.dataset.state;return !!document.querySelector('.flow-error')||(state==='live'&&Number(document.querySelector('.market-chart-client')?.dataset.sourceCandles)>=3);},null,{timeout:35000});
   const startMs=Date.now()-started,uiError=await p.locator('.flow-error').allTextContents();
   check(symbol+'-first-click-reaches-live',uiError.length===0&&await p.getByTestId('flow-status').getAttribute('data-state')==='live',{startMs,uiError});
   const live=await p.getByTestId('flow-status').innerText(),chart=await p.locator('.market-chart-client').first().evaluate(element=>({...element.dataset}));
   check(symbol+'-real-source-has-data',Number(chart.sourceCandles)>=3&&Number(chart.flowCount)>=3,{sourceCandles:chart.sourceCandles,flowCount:chart.flowCount});
   if(runs.length===0)await p.screenshot({path:out+'/live-first-page-start.png',fullPage:true});
   await p.getByRole('button',{name:'Durdur ve incele',exact:true}).click();
   await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='stopped');
   await p.getByRole('button',{name:'Kayıtları yenile',exact:true}).click();
   await p.waitForFunction(()=>!document.querySelector('[data-testid=flow-start]')?.disabled);
   const options=await picker.locator('option').evaluateAll(options=>options.map(x=>({id:x.value,label:x.textContent})).filter(x=>x.id)),created=options.filter(x=>!before.includes(x.id));
   check(symbol+'-one-readable-new-recording',created.length===1&&created[0].label.startsWith(symbol)&&!/·\s*0 KB\s*·/.test(created[0].label),created);
   const stopped=await p.locator('.market-chart-client').first().evaluate(element=>({...element.dataset}));
   await picker.selectOption(created[0].id);await p.getByRole('button',{name:'Oturumu aç',exact:true}).click();
   await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='recorded');
   const reopened=await p.locator('.market-chart-client').first().evaluate(element=>({...element.dataset}));
   check(symbol+'-new-recording-reopens-with-same-data',stopped.sourceCandles===reopened.sourceCandles&&stopped.flowCount===reopened.flowCount,{stopped:stopped.sourceCandles,reopened:reopened.sourceCandles});
   runs.push({symbol,scope:'new browser page and Blazor service scope',startMs,recordingId:created[0].id,live,sourceCandles:chart.sourceCandles,flowCount:chart.flowCount});
  }
  check('no-browser-errors',errors.length===0,errors);await p.screenshot({path:out+'/live-recording-reopened.png',fullPage:true});
 }catch(error){failure={message:error.message,stack:error.stack};if(p)await p.screenshot({path:out+'/live-start-failure.png',fullPage:true}).catch(()=>{});}
 finally{if(p){const stop=p.getByRole('button',{name:'Durdur ve incele',exact:true});if(await stop.count()&&await stop.isEnabled())await stop.click().catch(()=>{});}}
 return {passed:!failure,checks,runs,errors,failure,boundary:'Existing signed-in Chrome user, actual local application on port 5210, normal TLS public Binance metadata and aggregate trades, real local journals. No alert creation, Telegram sends or order actions.'};
}
