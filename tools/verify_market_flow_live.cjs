// Bounded live public GET + recording + reopen + navigation lifecycle E2E.
async page => {
  const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/market-flow-evidence';
  const context=await page.context().browser().newContext({viewport:{width:1440,height:1400}}),p=await context.newPage(),checks=[],errors=[];
  p.on('pageerror',e=>errors.push(e.message));
  const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
  const ready=()=>p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true');
  let failure;
  try {
    await p.goto('http://127.0.0.1:5199/uygulama/akis');await ready();
    await p.getByRole('button',{name:'Canlı kaydı başlat',exact:true}).click();
    await p.waitForFunction(()=>Number(document.querySelector('.market-chart-client')?.dataset.flowCount)>=3,{},{timeout:25000});
    check('real-source-first-pages',Number(await p.locator('.market-chart-client').getAttribute('data-flow-count'))>=3);
    const first=await p.getByTestId('flow-status').innerText();
    await p.waitForTimeout(4500);
    check('source-times-visible',(await p.getByTestId('flow-status').innerText()).includes('Son fiyat:')&&(await p.getByTestId('flow-status').innerText()).includes('Son güncelleme:'),{first,last:await p.getByTestId('flow-status').innerText()});
    await p.getByRole('button',{name:'Durdur ve incele',exact:true}).click();
    await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='stopped');
    const state=await p.locator('.market-chart-client').evaluate(el=>({...el.dataset}));
    const readout=await p.locator('.market-flow-readout').innerText();
    const options=await p.getByLabel('Kayıtlı oturum').locator('option').evaluateAll(els=>els.map(el=>el.value).filter(Boolean));
    check('durable-session-listed',options.length>0,options);
    await p.getByLabel('Kayıtlı oturum').selectOption(options[0]);await p.getByRole('button',{name:'Oturumu aç',exact:true}).click();
    await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='recorded');
    const reopened=await p.locator('.market-chart-client').evaluate(el=>({...el.dataset}));
    check('live-recording-reopen-identical',reopened.flowCount===state.flowCount&&reopened.cutoff===state.cutoff&&(await p.locator('.market-flow-readout').innerText())===readout,{state,reopened,recordingId:options[0]});
    await p.getByRole('button',{name:'Replay',exact:true}).click();await p.getByRole('slider').press('Home');
    check('live-recording-replay',await p.locator('.market-chart-client').getAttribute('data-flow-count')==='3');
    await p.setViewportSize({width:1440,height:2600});await p.mouse.move(1,1);await p.evaluate(()=>{document.activeElement?.blur();scrollTo(0,0);});await p.screenshot({path:out+'/live-session-replay.png',fullPage:true});
    await p.getByRole('button',{name:'Canlı kaydı başlat',exact:true}).click();
    await p.waitForFunction(()=>Number(document.querySelector('.market-chart-client')?.dataset.flowCount)>=3,{},{timeout:25000});
    const navId=(await p.getByLabel('Kayıtlı oturum').locator('option').evaluateAll(els=>els.map(el=>el.value).filter(Boolean)))[0];
    await p.locator('.side-nav').getByRole('link',{name:'Genel bakış',exact:true}).click();
    await p.waitForURL('**/uygulama');await p.locator('.flow-page').waitFor({state:'detached'});await ready();
    check('navigate-away-closes-page',await p.locator('.flow-page').count()===0,{navigationRecordingId:navId});
    check('no-browser-errors',errors.length===0,errors);
  }catch(e){failure=e.message;await p.screenshot({path:out+'/live-failure.png',fullPage:true}).catch(()=>{});}
  finally {
    const stop=p.getByRole('button',{name:'Durdur ve incele',exact:true});
    if(await stop.count()&&await stop.isEnabled())await stop.click().catch(()=>{});
    await p.goto('about:blank').catch(()=>{});await context.close();
  }
  return {passed:!failure,checks,errors,failure,boundary:'Actual public Binance futures aggregate trades and local recordings; no exchange account, paper trades, or orders'};
}
