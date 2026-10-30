// Repeatable UI E2E using the real saved-source service recording.
async page => {
  const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/market-flow-evidence';
  const context=await page.context().browser().newContext({viewport:{width:1440,height:1300},timezoneId:'Europe/Istanbul'});
  const p=await context.newPage(),checks=[],errors=[];
  p.on('pageerror',e=>errors.push(e.message));
  const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
  const state=()=>p.locator('.market-chart-client').evaluate(e=>({...e.dataset}));
  const ready=()=>p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true');
  const shot=async name=>{const size=p.viewportSize();await p.setViewportSize({...size,height:2800});await p.mouse.move(1,1);await p.evaluate(()=>{document.activeElement?.blur();scrollTo(0,0);});await p.locator('.market-chart').screenshot({path:out+'/'+name+'.png'});await p.setViewportSize(size);};
  let failure;
  try {
    await p.goto('http://127.0.0.1:5199/akis-dogrulama');await ready();
    const snapshot=await (await p.request.get('http://127.0.0.1:5199/flow-evidence/snapshot')).json();
    const full=await state();
    check('flow-panel-and-indicators',Number(full.flowCount)===snapshot.flow.length&&full.studyPanels==='4',full);
    check('flow-names-and-units',(await p.locator('.market-flow-readout').innerText()).includes('USDT')&&await p.getByRole('button',{name:'Alış / Satış / Delta',exact:true}).isVisible());
    check('last-bucket-partial-visible',(await p.locator('.market-flow-readout').innerText()).includes('Kısmi veri'));
    await p.getByRole('button',{name:'Replay',exact:true}).click();
    const compared=await p.evaluate(snapshot=>{
      const root=document.querySelector('.market-chart-client'),slider=root.querySelector('input[type=range]'),bad=[];
      for(let i=2;i<snapshot.flow.length;i++) {
        slider.value=String(i);slider.dispatchEvent(new Event('input',{bubbles:true}));
        const expected=snapshot.flow[i],actual=root.querySelector('.market-flow-readout');
        for(const key of ['buy','sell','delta']) {
          const value=key==='buy'?expected.buyQuote:key==='sell'?expected.sellQuote:expected.delta;
          if(Math.abs(Number(actual.dataset[key])-value)>1e-7)bad.push({i,key,value,actual:actual.dataset[key]});
        }
        if(Number(root.dataset.flowCount)!==i+1||Number(root.dataset.flowCutoff)!==Date.parse(expected.timestamp)/1000)bad.push({i,state:{...root.dataset}});
        const date=new Date(expected.timestamp).toLocaleString('tr-TR',{day:'2-digit',month:'2-digit',year:'numeric',hour:'2-digit',minute:'2-digit',second:'2-digit'});
        if(root.querySelector('[data-field=time]').textContent!==date)bad.push({i,date});
      }
      return {bars:snapshot.flow.length-2,bad:bad.slice(0,10)};
    },snapshot);
    check('all-recorded-buy-sell-delta-replay-prefixes',compared.bad.length===0,compared);
    await p.getByRole('slider').press('Home');
    check('no-future-flow-in-replay',(await state()).flowCount==='3',await state());
    await p.getByRole('button',{name:'Bir mum ilerle'}).click();
    check('step-flow-sync',(await state()).flowCount==='4'&&(await state()).flowCutoff===(await state()).cutoff);
    const before=await state();await p.getByRole('button',{name:'Alış / Satış / Delta',exact:true}).click();
    check('hide-flow-panel',(await state()).flowCount==='0'&&!(await p.locator('.market-flow-readout').isVisible()));
    await p.getByRole('button',{name:'Alış / Satış / Delta',exact:true}).click();
    check('show-flow-preserves-replay',(await state()).cutoff===before.cutoff&&(await state()).flowCount==='4');
    await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();
    const canvas=p.locator('.market-canvas');await canvas.scrollIntoViewIfNeeded();const box=await canvas.boundingBox();
    await p.mouse.move(box.x+box.width*.6,box.y+box.height*.94);
    const hovered=await p.evaluate(snapshot=>{
      const time=document.querySelector('[data-field=time]').textContent;
      const index=snapshot.flow.findIndex(row=>new Date(row.timestamp).toLocaleString('tr-TR',{day:'2-digit',month:'2-digit',year:'numeric',hour:'2-digit',minute:'2-digit',second:'2-digit'})===time);
      return {index,delta:Number(document.querySelector('.market-flow-readout').dataset.delta),expected:snapshot.flow[index]?.delta};
    },snapshot);
    check('flow-pane-crosshair-same-time',hovered.index>=0&&Math.abs(hovered.delta-hovered.expected)<1e-7,hovered);
    await shot('recorded-flow-desktop');
    await p.setViewportSize({width:390,height:1200});
    const mobile=await p.evaluate(()=>({overflow:document.documentElement.scrollWidth-innerWidth,targets:[...document.querySelectorAll('.market-studies button')].map(e=>({width:e.getBoundingClientRect().width,height:e.getBoundingClientRect().height}))}));
    check('mobile-flow-controls',mobile.overflow<=0&&mobile.targets.every(r=>r.width>=44&&r.height>=44),mobile);
    await p.getByRole('button',{name:'Replay',exact:true}).click();await p.getByRole('slider').press('Home');await shot('recorded-flow-mobile');
    await p.goto('http://127.0.0.1:5199/uygulama/akis');await ready();
    check('explicit-start-empty-state',await p.getByRole('button',{name:'Canlı kaydı başlat',exact:true}).isEnabled()&&await p.getByRole('button',{name:'Durdur ve incele',exact:true}).isDisabled());
    check('recording-source-boundary',(await p.locator('.flow-page').innerText()).includes('5 saniye')&&(await p.locator('.flow-page').innerText()).includes('kısmi'));
    const targets=await p.locator('.flow-actions button,.flow-recordings button,.flow-recordings select').evaluateAll(els=>els.map(el=>({width:el.getBoundingClientRect().width,height:el.getBoundingClientRect().height})));
    check('mobile-page-actions',targets.every(r=>r.width>=44&&r.height>=44)&&await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),targets);
    check('no-runtime-errors',errors.length===0,errors);
  }catch(e){failure=e.message;await p.screenshot({path:out+'/failure.png',fullPage:true}).catch(()=>{});}
  await context.close();return {passed:!failure,checks,errors,failure,boundary:'Recorded genuine public trades through service persistence and browser chart; connection failures separately simulated'};
}
