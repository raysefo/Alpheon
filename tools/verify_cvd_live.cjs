// Bounded public-data run; fresh Blazor circuit reopens a real durable recording.
async page => {
 const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/cvd-evidence';
 const context=await page.context().browser().newContext({viewport:{width:1440,height:1200},timezoneId:'Europe/Istanbul'}),p=await context.newPage(),checks=[],errors=[];
 p.on('pageerror',e=>errors.push(e.message));
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
 const ready=()=>p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true');
 const capture=()=>p.locator('.market-chart-client').evaluate(e=>({count:e.dataset.cvdCount,cutoff:e.dataset.cvdCutoff,points:JSON.parse(e.dataset.cvdPoints),mode:e.querySelector('.market-cvd').dataset.mode,anchor:e.querySelector('.market-cvd').dataset.anchor,readout:{...e.querySelector('[data-cvd-readout]').dataset}}));
 let failure,recordingId,stopped;
 try {
  await p.goto('http://127.0.0.1:5199/uygulama/akis');await ready();await p.getByRole('button',{name:'Canlı kaydı başlat',exact:true}).click();
  await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='live'&&Number(document.querySelector('.market-chart-client')?.dataset.cvdCount)>=3,{},{timeout:25000});
  const first=await capture();check('real-public-source-CVD-ready',Number(first.count)>=3&&first.points.length>=1);
  let previous=first,observed;
  for(let i=0;i<45;i++){
   await p.waitForTimeout(400);const next=await capture();
   if(next.cutoff===previous.cutoff&&next.points.flat().at(-1)?.value!==previous.points.flat().at(-1)?.value){observed={cutoff:next.cutoff,before:previous.points.flat().at(-1)?.value,after:next.points.flat().at(-1)?.value};break;}previous=next;
  }
  check('actual-same-bar-CVD-updates-once',!!observed,observed);
  await p.getByRole('button',{name:'Durdur ve incele',exact:true}).click();await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='stopped');stopped=await capture();
  recordingId=(await p.getByLabel('Kayıtlı oturum').locator('option').evaluateAll(es=>es.map(e=>e.value).filter(Boolean)))[0];
  check('stopped-CVD-and-recording-present',!!recordingId&&Number(stopped.count)>=3,{recordingId,count:stopped.count,cutoff:stopped.cutoff});
  await p.goto('about:blank');await p.goto('http://127.0.0.1:5199/uygulama/akis');await ready();check('new-circuit-empty-CVD',await p.locator('.market-cvd').isHidden());
  await p.getByLabel('Kayıtlı oturum').selectOption(recordingId);await p.getByRole('button',{name:'Oturumu aç',exact:true}).click();await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='recorded'&&Number(document.querySelector('.market-chart-client')?.dataset.cvdCount)>=3);
  const reopened=await capture();check('cold-reopen-identical-CVD',JSON.stringify(stopped)===JSON.stringify(reopened),{recordingId,count:reopened.count,segments:reopened.points.length});
  await p.locator('.market-cvd').scrollIntoViewIfNeeded();await p.locator('.market-cvd').screenshot({path:out+'/cvd-live-controls.png'});await p.locator('.market-canvas').scrollIntoViewIfNeeded();await p.locator('.market-canvas').screenshot({path:out+'/cvd-live-chart.png'});
  await p.getByRole('button',{name:'Replay',exact:true}).click();await p.getByRole('slider').press('Home');const replay=await capture();
  check('real-recording-Replay-no-future-CVD',replay.count==='3'&&replay.cutoff===await p.locator('.market-chart-client').getAttribute('data-cutoff'));
  await p.getByLabel('CVD başlangıç türü').selectOption('anchor');const anchor=await p.getByLabel('CVD başlangıç mumu',{exact:true}).locator('option').nth(1).getAttribute('value');await p.getByLabel('CVD başlangıç mumu',{exact:true}).selectOption(anchor);const anchored=await capture();
  check('real-recording-selected-anchor',anchored.count==='2'&&String(anchored.points[0][0].time)===anchor&&anchored.readout.partial==='false');
  check('no-browser-errors',errors.length===0,errors);
 }catch(e){failure=e.message;await p.screenshot({path:out+'/live-failure.png',fullPage:true}).catch(()=>{});}
 finally{const stop=p.getByRole('button',{name:'Durdur ve incele',exact:true});if(await stop.count()&&await stop.isEnabled())await stop.click().catch(()=>{});await p.goto('about:blank').catch(()=>{});await context.close();}
 return {passed:!failure,checks,errors,failure,recordingId,stopped,boundary:'Actual public Binance SOLUSDT trades through production service, local files and fresh Blazor circuit; no account, worker or order writes.'};
}
