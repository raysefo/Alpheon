// Full browser component/Blazor workflow, with Python engine-generated reference data.
async page => {
  const output='C:/Users/User/source/repos/Alpheon/.playwright-mcp/indicator-evidence';
  const context=await page.context().browser().newContext({viewport:{width:1440,height:1200},timezoneId:'Europe/Istanbul'});
  const p=await context.newPage(), checks=[], errors=[];
  p.on('pageerror',e=>errors.push(e.message));
  const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
  const root=()=>p.locator('.market-chart-client');
  const state=()=>root().evaluate(e=>({...e.dataset}));
  const ready=()=>p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true');
  const select=async index=>p.getByRole('slider').evaluate((el,index)=>{el.value=String(index);el.dispatchEvent(new Event('input',{bubbles:true}));},index);
  const shot=async name=>{
    const size=p.viewportSize();await p.setViewportSize({...size,height:2400});
    await p.mouse.move(1,1);await p.evaluate(()=>{document.activeElement?.blur();scrollTo(0,0);});
    await p.locator('.market-chart').screenshot({path:output+'/'+name+'.png'});await p.setViewportSize(size);
  };
  let failure;
  try {
    await p.goto('http://127.0.0.1:5199/gosterge-dogrulama');await ready();
    const modules=await p.evaluate(()=>performance.getEntriesByType('resource').filter(r=>r.name.includes('market-chart-indicators.js')).map(r=>r.name));
    check('indicator-module-standard-static-path',modules.length>0&&modules.every(url=>url.startsWith('http://127.0.0.1:5199/js/')),modules);
    const evidence=await (await p.request.get('http://127.0.0.1:5199/indicator-evidence/snapshot')).json();
    for(const item of evidence.cases) {
      await p.getByLabel('Doğrulama örneği').selectOption(item.id);
      const period=JSON.parse(item.strategyRun.config).atr_period;
      await p.locator('[data-study=atr]').filter({hasText:'ATR '+period}).waitFor();
      check('settings-'+period,(await p.locator('[data-field=indicator-source]').innerText()).includes('Kayıtlı strateji ayarları'));
      await p.getByRole('button',{name:'Replay',exact:true}).click();
      const comparison=await p.evaluate(item=>{
        const root=document.querySelector('.market-chart-client'),slider=root.querySelector('input[type=range]');
        let compared=0,maxError=0;const failures=[];
        for(let i=2;i<item.candles.length;i++) {
          slider.value=String(i);slider.dispatchEvent(new Event('input',{bubbles:true}));
          for(const key of Object.keys(item.expected[i])) {
            const str=root.querySelector('[data-indicator='+key+']').dataset.value, actual=str===''?null:Number(str), expected=item.expected[i][key];
            const error=actual===null||expected===null?actual===expected?0:Infinity:Math.abs(actual-expected);
            maxError=Math.max(maxError,error);compared++;
            if(error>1e-8+Math.abs(expected||0)*1e-9)failures.push({i,key,actual,expected});
          }
          const counts=JSON.parse(root.dataset.indicatorCounts);
          for(const key of Object.keys(counts))if(counts[key]!==item.expected.slice(0,i+1).filter(r=>r[key]!=null).length)failures.push({i,key,counts});
          if(Number(root.dataset.indicatorCutoff)!==Date.parse(item.candles[i].timestamp)/1000)failures.push({i,cutoff:root.dataset.indicatorCutoff});
        }
        return {compared,maxError,failures:failures.slice(0,10)};
      },item);
      check('engine-parity-and-no-future-points-'+period,comparison.failures.length===0,comparison);
      await select(10);
      check('warmup-is-empty-'+period,await p.locator('[data-indicator=ema200]').getAttribute('data-value')==='');
      await select(199);
      check('EMA200-first-value-'+period,JSON.parse((await state()).indicatorCounts).ema200===1);
      await select(198);await p.getByRole('button',{name:'Bir mum ilerle'}).click();
      check('step-updates-indicators-'+period,JSON.parse((await state()).indicatorCounts).ema200===1);
      await shot('configured-'+period);
      const before=await state();
      await p.getByRole('button',{name:'RSI 14',exact:true}).click();
      check('toggle-off-'+period,!(await state()).indicatorCounts.includes('rsi')&&await p.locator('[data-indicator=rsi]').count()===0);
      await p.getByRole('button',{name:'RSI 14',exact:true}).click();
      check('toggle-on-preserves-replay-'+period,(await state()).cutoff===before.cutoff&&(await state()).studyPanels==='2');
      await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();
      const canvas=p.locator('.market-canvas');await canvas.scrollIntoViewIfNeeded();
      let box=await canvas.boundingBox();
      await p.mouse.move(box.x+box.width*.55,box.y+box.height*.74);
      const hover=await p.evaluate(item=>{
        const date=document.querySelector('[data-field=time]').textContent;
        const i=item.candles.findIndex(c=>new Date(c.timestamp).toLocaleString('tr-TR',{day:'2-digit',month:'2-digit',year:'numeric',hour:'2-digit',minute:'2-digit'})===date);
        const rsi=Number(document.querySelector('[data-indicator=rsi]').dataset.value);
        return {i,rsi,expected:item.expected[i]?.rsi};
      },item);
      check('RSI-pane-crosshair-sync-'+period,hover.i>=0&&hover.i<329&&Math.abs(hover.rsi-hover.expected)<1e-8,hover);
    }
    const edges=await p.evaluate(async item=>{
      const {create}=await import('/Components/MarketChart.razor.js');
      const host=document.createElement('div');document.querySelector('.market-chart').append(host);
      const rows=item.candles.map(c=>({...c,time:Date.parse(c.timestamp)/1000}));
      const base={symbol:item.symbol,asset:'USDT',candles:rows.slice(0,206),trades:[],positions:[],strategyRun:item.strategyRun};
      const widget=create(host,base),values=()=>Object.fromEntries([...host.querySelectorAll('[data-indicator]')].map(e=>[e.dataset.indicator,e.dataset.value]));
      const prefix=values();
      widget.update({...base,candles:rows.map((c,i)=>i<206?c:{...c,open:c.open*10,high:c.high*10,low:c.low*10,close:c.close*10})});
      host.querySelector('[data-command=replay]').click();
      const slider=host.querySelector('input[type=range]');slider.value='205';slider.dispatchEvent(new Event('input',{bubbles:true}));
      const changedFuture=values();
      const extremes={};
      for(const mode of ['flat','up','down']) {
        const candles=rows.slice(0,220).map((c,i)=>{const close=mode==='flat'?100:mode==='up'?100+i:500-i;return {...c,open:close,high:close+1,low:close-1,close};});
        widget.update({...base,symbol:mode,candles});extremes[mode]=Number(host.querySelector('[data-indicator=rsi]').dataset.value);
      }
      widget.update({...base,strategyRun:{config:'broken'}});const fallback=host.querySelector('[data-field=indicator-source]').textContent;
      widget.update({...base,strategyRun:{config:{atr_period:7,stop_atr_multiplier:2.4,signal_timeframe:'1h',regime_timeframe:'4h'}}});
      const mtf=host.querySelector('[data-field=indicator-source]').textContent;
      widget.update({...base,candles:[]});const empty={...host.dataset},emptyReadout=values();
      widget.dispose();host.remove();return {prefix,changedFuture,extremes,fallback,mtf,empty,emptyReadout};
    },evidence.cases[0]);
    check('prefix-unchanged-when-future-prices-change',JSON.stringify(edges.prefix)===JSON.stringify(edges.changedFuture),edges.prefix);
    check('RSI-flat-up-down',edges.extremes.flat===50&&edges.extremes.up===100&&edges.extremes.down===0,edges.extremes);
    check('invalid-settings-fallback-labelled',edges.fallback.includes('Grafik varsayılanları'),edges.fallback);
    check('MTF-risk-ATR-boundary-labelled',edges.mtf.includes('risk ATR değeri farklı olabilir'),edges.mtf);
    check('empty-data-clears-indicators',Object.values(edges.emptyReadout).every(v=>v==='')&&Object.values(JSON.parse(edges.empty.indicatorCounts)).every(v=>v===0),edges.empty);
    await p.setViewportSize({width:390,height:1200});
    await p.getByRole('button',{name:'Replay',exact:true}).click();await select(220);
    const mobile=await p.evaluate(()=>({overflow:document.documentElement.scrollWidth-innerWidth,targets:[...document.querySelectorAll('.market-studies button:not([hidden])')].map(e=>({width:e.getBoundingClientRect().width,height:e.getBoundingClientRect().height}))}));
    check('mobile-indicators',mobile.overflow<=0&&mobile.targets.every(r=>r.width>=44&&r.height>=44),mobile);
    await shot('mobile');
    await p.goto('http://127.0.0.1:5199/uygulama');await ready();
    check('dashboard-default-source-visible',(await p.locator('[data-field=indicator-source]').innerText()).includes('Grafik varsayılanları'));
    await p.getByRole('button',{name:'ETHTRY',exact:true}).click();
    await p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.symbol==='ETHTRY');
    check('benchmark-and-studies-coexist',(await state()).benchmarkCount==='240'&&(await state()).studyPanels==='3',await state());
    await p.getByRole('button',{name:'RSI 14',exact:true}).click();
    check('benchmark-survives-pane-toggle',(await state()).benchmarkCount==='240'&&(await state()).studyPanels==='2');
    await p.getByRole('button',{name:'ATR 20',exact:true}).click();
    await p.getByRole('button',{name:'EMA 20 / 50 / 200',exact:true}).click();
    check('all-studies-off-benchmark-retained',(await state()).indicatorCounts==='{}'&&(await state()).studyPanels==='1'&&(await state()).benchmarkCount==='240',await state());
    await p.getByRole('button',{name:'ATR 20',exact:true}).click();
    await p.getByRole('button',{name:'EMA 20 / 50 / 200',exact:true}).click();
    const beforeRefresh=await state();
    await p.getByRole('button',{name:'Veriyi yenile',exact:true}).click();
    await p.waitForFunction(revision=>Number(document.querySelector('.market-chart-client')?.dataset.revision)>revision,Number(beforeRefresh.revision));
    check('refresh-preserves-study-selection',!(await state()).indicatorCounts.includes('rsi')&&(await state()).benchmarkCount==='240'&&(await state()).studyPanels==='2');
    check('no-browser-errors',errors.length===0,errors);
  }catch(e){failure=e.message;await p.screenshot({path:output+'/failure.png',fullPage:true}).catch(()=>{});}
  await context.close();
  return {passed:!failure,checks,errors,failure,boundary:'Real candles, offline Python indicator reference, local UI; no trading rules changed or live paper validation'};
}
