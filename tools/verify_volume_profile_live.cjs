// Bounded real public-data recording; cold reload proves the profile is rebuilt from disk.
async page => {
  const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/volume-profile-evidence';
  const context=await page.context().browser().newContext({viewport:{width:1440,height:1200},timezoneId:'Europe/Istanbul'}),p=await context.newPage(),checks=[],errors=[];
  p.on('pageerror',e=>errors.push(e.message));
  const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
  const ready=()=>p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true');
  const capture=async()=>{
    await p.evaluate(async()=>{await new Promise(requestAnimationFrame);await new Promise(requestAnimationFrame);});
    return await p.locator('.market-profile').evaluate(e=>({data:{...e.dataset},rows:[...e.querySelectorAll('[data-vp-price]')].map(r=>({...r.dataset}))}));
  };
  let failure,recordingId,stopped;
  try {
    await p.goto('http://127.0.0.1:5199/uygulama/akis');await ready();
    await p.getByRole('button',{name:'Canlı kaydı başlat',exact:true}).click();
    await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='live'&&document.querySelector('.market-profile')?.dataset.state==='ready',{},{timeout:25000});
    check('actual-public-source-profile-ready',(await capture()).data.state==='ready');
    let previous=await capture(),observed;
    for(let i=0;i<45;i++){
      await p.waitForTimeout(400);const next=await capture();
      if(next.data.cutoff===previous.data.cutoff&&next.data.total!==previous.data.total){observed={before:previous.data.total,after:next.data.total,cutoff:next.data.cutoff};break;}
      previous=next;
    }
    check('actual-same-bar-volume-updates-profile',!!observed,observed);
    await p.getByRole('button',{name:'Durdur ve incele',exact:true}).click();await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='stopped');
    await p.getByLabel('Görünür mum',{exact:true}).selectOption('500');await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();stopped=await capture();
    recordingId=(await p.getByLabel('Kayıtlı oturum').locator('option').evaluateAll(es=>es.map(e=>e.value).filter(Boolean)))[0];
    check('stopped-profile-has-POC-and-value-area',stopped.data.state==='ready'&&Number(stopped.data.coverage)>=.7&&stopped.rows.length>0,{recordingId,summary:stopped.data});
    await p.goto('about:blank');await p.goto('http://127.0.0.1:5199/uygulama/akis');await ready();
    check('fresh-circuit-starts-empty',await p.locator('.market-profile').isHidden());
    await p.getByLabel('Kayıtlı oturum').selectOption(recordingId);await p.getByRole('button',{name:'Oturumu aç',exact:true}).click();await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='recorded'&&document.querySelector('.market-profile')?.dataset.state==='ready');
    await p.getByLabel('Görünür mum',{exact:true}).selectOption('500');await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();const reopened=await capture();
    check('cold-reopen-identical-rows-POC-VA-and-totals',JSON.stringify(stopped)===JSON.stringify(reopened),{recordingId,rows:reopened.rows.length,total:reopened.data.total});
    await p.locator('.market-profile').scrollIntoViewIfNeeded();await p.locator('.market-profile').screenshot({path:out+'/profile-live-recording.png'});
    await p.getByRole('button',{name:'Replay',exact:true}).click();await p.getByRole('slider').press('Home');const replay=await capture();
    check('real-recording-Replay-prefix',replay.data.count==='3'&&replay.data.to===await p.locator('.market-chart-client').getAttribute('data-cutoff')&&Number(await p.locator('.market-chart-client').getAttribute('data-profile-lines'))>=2,{count:replay.data.count,cutoff:replay.data.to,total:replay.data.total});
    check('no-browser-errors',errors.length===0,errors);
  }catch(e){failure=e.message;await p.screenshot({path:out+'/live-failure.png',fullPage:true}).catch(()=>{});}
  finally {const stop=p.getByRole('button',{name:'Durdur ve incele',exact:true});if(await stop.count()&&await stop.isEnabled())await stop.click().catch(()=>{});await p.goto('about:blank').catch(()=>{});await context.close();}
  return {passed:!failure,checks,errors,failure,recordingId,stopped,boundary:'Actual public Binance SOLUSDT aggregate trades, production service and chart in loopback preview, fresh Blazor circuit reopens durable recording; no orders/accounts/workers.'};
}
