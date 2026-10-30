// One bounded real public-data run; no account credentials or order endpoints.
async page => {
  const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/market-flow-evidence';
  const context=await page.context().browser().newContext({viewport:{width:1440,height:1200},timezoneId:'Europe/Istanbul'}),p=await context.newPage(),checks=[],errors=[];
  p.on('pageerror',e=>errors.push(e.message));
  const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
  const capture=()=>p.locator('.market-footprint').evaluate(e=>({state:e.dataset.state,cutoff:e.dataset.cutoff,eligible:e.dataset.eligible,footer:[...e.querySelectorAll('tfoot td')].map(c=>({...c.dataset})),cells:[...e.querySelectorAll('[data-fp-cell]')].map(c=>({...c.dataset}))}));
  let failure,recordingId;
  try {
    await p.goto('http://127.0.0.1:5199/uygulama/akis');await p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true');
    // This session was written before footprint existed, with unchanged version 1 raw rows.
    const oldId='61a1a88556944d1882e2016d6388f448';
    await p.getByLabel('Kayıtlı oturum').selectOption(oldId);await p.getByRole('button',{name:'Oturumu aç',exact:true}).click();
    await p.waitForFunction(()=>document.querySelector('.market-footprint')?.dataset.state==='ready');
    const old=await capture();check('pre-footprint-version1-recording-reconstructed',Number(old.eligible)>=3&&old.cells.length>0,{id:oldId,eligible:old.eligible});
    await p.getByRole('button',{name:'Canlı kaydı başlat',exact:true}).click();
    await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='live'&&document.querySelector('.market-footprint')?.dataset.state==='ready',{},{timeout:25000});
    let previous=await capture(),observed=null;
    for(let i=0;i<45;i++) {
      await p.waitForTimeout(400);const next=await capture();
      if(next.cutoff===previous.cutoff&&JSON.stringify(next.cells)!==JSON.stringify(previous.cells)){observed={before:previous.footer.at(-1),after:next.footer.at(-1),cutoff:next.cutoff};break;}
      previous=next;
    }
    check('actual-live-same-5-second-bar-updated',observed!==null,observed);
    await p.getByRole('button',{name:'Durdur ve incele',exact:true}).click();
    await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='stopped');
    const stopped=await capture();check('live-levels-and-totals-present',stopped.state==='ready'&&stopped.cells.length>0&&stopped.footer.every(f=>Number(f.buy)>=0&&Number(f.sell)>=0),{eligible:stopped.eligible,levels:stopped.cells.length});
    recordingId=(await p.getByLabel('Kayıtlı oturum').locator('option').evaluateAll(els=>els.map(el=>el.value).filter(Boolean)))[0];
    await p.getByLabel('Kayıtlı oturum').selectOption(recordingId);await p.getByRole('button',{name:'Oturumu aç',exact:true}).click();
    await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='recorded');
    const reopened=await capture();check('real-recording-reopen-exact-footprint',JSON.stringify(stopped)===JSON.stringify(reopened),{recordingId,stopped:stopped.footer,reopened:reopened.footer});
    await p.getByRole('button',{name:'Replay',exact:true}).click();await p.getByRole('slider').press('Home');
    const replay=await capture();check('real-recording-Replay-three-bars',replay.eligible==='3'&&replay.footer.length===3&&replay.cells.every(c=>Number(c.fpTime)<=Number(replay.cutoff)),{cutoff:replay.cutoff,columns:replay.footer.length});
    await p.locator('.market-footprint').scrollIntoViewIfNeeded();await p.locator('.market-footprint').screenshot({path:out+'/footprint-live-replay.png'});
    check('no-browser-errors',errors.length===0,errors);
  }catch(e){failure=e.message;await p.screenshot({path:out+'/footprint-live-failure.png',fullPage:true}).catch(()=>{});}
  finally {const stop=p.getByRole('button',{name:'Durdur ve incele',exact:true});if(await stop.count()&&await stop.isEnabled())await stop.click().catch(()=>{});await p.goto('about:blank').catch(()=>{});await context.close();}
  return {passed:!failure,checks,errors,failure,recordingId,boundary:'Actual public Binance SOLUSDT trades; local preview persistence and production chart component. No account/order/engine writes.'};
}
