// Run with Playwright browser_run_code_unsafe({filename:'tools/verify_real_chart.cjs'}).
async (page) => {
  const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/real-chart-evidence';
  const context=await page.context().browser().newContext({viewport:{width:1440,height:1200},timezoneId:'Europe/Istanbul'});
  const p=await context.newPage(), checks=[], errors=[];
  p.on('pageerror',e=>errors.push(e.message));
  const check=(name,passed,detail)=>checks.push({name,passed,detail});
  const ready=()=>p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true');
  const shot=async name=>{
    const size=p.viewportSize();
    const height=await p.evaluate(()=>document.documentElement.scrollHeight);
    await p.setViewportSize({...size,height:Math.max(size.height,height+100)});
    await p.evaluate(()=>{document.activeElement?.blur();window.scrollTo(0,0);});
    await p.mouse.move(1,1);
    await p.screenshot({path:out+'/'+name+'.png',fullPage:true});
    await p.setViewportSize(size);
  };
  let failure;
  try {
    await p.goto('http://127.0.0.1:5199/grafik-dogrulama'); await ready();
    const contrast=await p.locator('.market-readout').evaluate(el=>{
      const lum=color=>{const rgb=color.match(/[\d.]+/g).slice(0,3).map(v=>{v=Number(v)/255;return v<=.04045?v/12.92:((v+.055)/1.055)**2.4;});return rgb[0]*.2126+rgb[1]*.7152+rgb[2]*.0722;};
      const style=getComputedStyle(el), a=lum(style.color), b=lum(style.backgroundColor);
      return {ratio:(Math.max(a,b)+.05)/(Math.min(a,b)+.05),color:style.color,background:style.backgroundColor};
    });
    check('readout-contrast-at-least-4.5',contrast.ratio>=4.5,contrast);
    const snapshot=await (await p.request.get('http://127.0.0.1:5199/chart-evidence/snapshot')).json();
    check('paper-ledger-boundary-visible',(await p.getByTestId('ledger-status').innerText()).includes('henüz doğrulanamadı'),snapshot.ledger);
    for (const item of snapshot.cases) {
      await p.getByLabel('Doğrulama örneği').selectOption(item.id);
      await p.waitForFunction(n=>document.querySelector('.market-chart-client')?.dataset.totalCandles===String(n),item.candles.length);
      const initial=await p.locator('.market-chart-client').evaluate(el=>({...el.dataset}));
      check(item.label+': correct symbol/candles/volume/trades',initial.symbol===item.symbol&&Number(initial.volumeCount)===item.candles.length&&initial.markerCount==='2'&&initial.rejectedCandles==='0',initial);
      await p.getByRole('button',{name:'Replay',exact:true}).click();
      // Full source-to-DTO-to-Blazor-to-JS comparison, every selectable closed candle.
      const values=await p.evaluate(item=>{
        const root=document.querySelector('.market-chart-client'), slider=root.querySelector('input[type=range]');
        const smallest=Math.min(...item.candles.map(c=>c.low)), precision=smallest<.01?8:smallest<1?6:smallest<100?4:2;
        const f=(v,d)=>Number(v).toLocaleString('tr-TR',{maximumFractionDigits:d});
        const mismatches=[];
        for(let i=2;i<item.candles.length;i++) {
          slider.value=String(i);slider.dispatchEvent(new Event('input',{bubbles:true}));
          const c=item.candles[i], time=Date.parse(c.timestamp)/1000;
          const expected={open:'Açılış '+f(c.open,precision),high:'Yüksek '+f(c.high,precision),low:'Düşük '+f(c.low,precision),close:'Kapanış '+f(c.close,precision),volume:'Hacim '+f(c.volume,6),
            time:new Date(time*1000).toLocaleString('tr-TR',{day:'2-digit',month:'2-digit',year:'numeric',hour:'2-digit',minute:'2-digit'})};
          for(const [key,value] of Object.entries(expected)) if(root.querySelector('[data-field='+key+']').textContent!==value) mismatches.push({i,key,expected:value});
          const markerCount=item.trades.filter(t=>Date.parse(t.timestamp)/1000<time+14400).length;
          if(root.dataset.cutoff!==String(time)||Number(root.dataset.renderedCandles)!==i+1||Number(root.dataset.volumeCount)!==i+1||Number(root.dataset.markerCount)!==markerCount) mismatches.push({i,state:{...root.dataset},markerCount});
        }
        return {checked:item.candles.length-2,mismatches};
      },item);
      check(item.label+': all OHLCV/local time/replay prefixes',values.mismatches.length===0,values);
      const selectIndex=async i=>p.getByRole('slider').evaluate((el,i)=>{el.value=String(i);el.dispatchEvent(new Event('input',{bubbles:true}));},i);
      await selectIndex(item.entryIndex-1);
      check(item.label+': no future entry',await p.locator('.market-chart-client').getAttribute('data-marker-count')==='0');
      await p.getByRole('button',{name:'Bir mum ilerle'}).click();
      const entry=await p.locator('.market-trade-readout').innerText();
      const precision=Math.min(...item.candles.map(c=>c.low))<100?4:2;
      const price=value=>Number(value).toLocaleString('tr-TR',{maximumFractionDigits:precision});
      check(item.label+': entry direction and stored price',entry.includes(item.archiveRow.direction)&&entry.includes('Giriş')&&entry.includes(price(item.archiveRow.entry_price)),entry);
      await selectIndex(item.exitIndex-1);
      check(item.label+': no future exit',await p.locator('.market-chart-client').getAttribute('data-marker-count')==='1');
      await p.getByRole('button',{name:'Bir mum ilerle'}).click();
      const exit=await p.locator('.market-trade-readout').innerText();
      const expectedNet=Number(item.archiveRow.net_pnl).toLocaleString('tr-TR',{maximumFractionDigits:2});
      check(item.label+': exit price and archive net PnL',exit.includes('Kapanış')&&exit.includes(price(item.archiveRow.exit_price))&&exit.includes('net '+expectedNet+' USDT'),exit);
      await shot('case-'+item.id+'-replay');
      await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();
      await p.locator('.market-canvas').scrollIntoViewIfNeeded();
      const box=await p.locator('.market-canvas').boundingBox();
      await p.mouse.move(box.x+box.width*.4,box.y+box.height*.2);
      const hovered=await p.locator('.market-readout').innerText();
      const hoverVerified=await p.evaluate(item=>{
        const root=document.querySelector('.market-chart-client'), value=key=>root.querySelector('[data-field='+key+']').textContent;
        const candle=item.candles.find(c=>new Date(c.timestamp).toLocaleString('tr-TR',{day:'2-digit',month:'2-digit',year:'numeric',hour:'2-digit',minute:'2-digit'})===value('time'));
        if(!candle||candle===item.candles.at(-1)) return false;
        const precision=Math.min(...item.candles.map(c=>c.low))<100?4:2;
        return [['open','Açılış'],['high','Yüksek'],['low','Düşük'],['close','Kapanış'],['volume','Hacim']].every(([key,label])=>value(key)===label+' '+Number(candle[key]).toLocaleString('tr-TR',{maximumFractionDigits:key==='volume'?6:precision}));
      },item);
      check(item.label+': real crosshair exact source OHLCV',hoverVerified,hovered);
      const before=await p.locator('.market-chart-client').evaluate(el=>({...el.dataset}));
      await p.mouse.wheel(0,-300);
      await p.waitForFunction(before=>Number(document.querySelector('.market-chart-client').dataset.rangeTo)-Number(document.querySelector('.market-chart-client').dataset.rangeFrom)<Number(before.rangeTo)-Number(before.rangeFrom),before);
      check(item.label+': wheel zoom',true);
      const zoomed=await p.locator('.market-chart-client').evaluate(el=>({...el.dataset}));
      await p.mouse.move(box.x+box.width*.3,box.y+box.height*.2);
      await p.mouse.down();await p.mouse.move(box.x+box.width*.6,box.y+box.height*.2,{steps:10});await p.mouse.up();
      await p.waitForFunction(z=>Math.abs(Number(document.querySelector('.market-chart-client').dataset.rangeFrom)-Number(z.rangeFrom))>1,zoomed);
      check(item.label+': drag pan',true);
    }
    // Boundary perturbations are explicitly synthetic timestamps on genuine market candles.
    const edge=await p.evaluate(async item=>{
      const {create}=await import('/Components/MarketChart.razor.js');
      const host=document.createElement('div'); document.querySelector('.market-chart').append(host);
      const rows=item.candles.map(c=>({...c,time:Date.parse(c.timestamp)/1000}));
      const trade=time=>({time,action:'OPEN',direction:'LONG',price:rows[10].close,netPnl:0});
      const base={symbol:item.symbol,asset:'USDT',candles:rows,trades:[trade(rows[0].time-1),trade(rows.at(-1).time+14400),trade(rows[10].time+7200)],positions:[]};
      const widget=create(host,base), full={...host.dataset};
      host.querySelector('[data-command=replay]').click();
      const slider=host.querySelector('input[type=range]');slider.value='10';slider.dispatchEvent(new Event('input',{bubbles:true}));
      const within={...host.dataset}, readout=host.querySelector('.market-trade-readout').textContent;
      widget.update({...base,candles:rows.filter((_,i)=>i!==10)});
      host.querySelector('[data-command=reset]').click();
      const gap={...host.dataset};widget.dispose();host.remove();
      return {full,within,gap,readout};
    },snapshot.cases[0]);
    check('out-of-window-trades-not-clamped',edge.full.markerCount==='1',edge.full);
    check('intra-bar-trade-visible-with-completed-replay-candle',edge.within.markerCount==='1'&&edge.readout.includes('Giriş'),edge);
    check('gap-trade-not-clamped-to-previous-candle',edge.gap.markerCount==='0',edge.gap);
    await p.setViewportSize({width:390,height:1100});
    await p.getByRole('button',{name:'Replay',exact:true}).click();
    await p.getByRole('slider').press('Home');
    check('mobile-no-overflow',await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
    const targets=await p.locator('.market-replay button,.market-replay select,.market-replay input').evaluateAll(els=>els.map(el=>({width:el.getBoundingClientRect().width,height:el.getBoundingClientRect().height})));
    check('mobile-replay-touch-targets',targets.every(r=>r.width>=44&&r.height>=44),targets);
    await shot('mobile-replay');
    const utcContext=await page.context().browser().newContext({timezoneId:'UTC'});
    try {
      const utc=await utcContext.newPage();
      await utc.goto('http://127.0.0.1:5199/grafik-dogrulama');
      await utc.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true');
      const last=snapshot.cases[0].candles.at(-1);
      const expected=await utc.evaluate(time=>new Date(time).toLocaleString('tr-TR',{day:'2-digit',month:'2-digit',year:'numeric',hour:'2-digit',minute:'2-digit'}),last.timestamp);
      check('UTC-browser-same-candle-different-local-label',(await utc.locator('[data-field=time]').innerText())===expected&&Number(await utc.locator('.market-chart-client').getAttribute('data-cutoff'))===Date.parse(last.timestamp)/1000,{expected});
    } finally {await utcContext.close();}
    check('no-runtime-errors',errors.length===0,errors);
  } catch(e) {failure=e.message;await p.screenshot({path:out+'/failure.png',fullPage:true}).catch(()=>{});}
  await context.close();
  return {passed:!failure&&checks.every(c=>c.passed),checks,errors,failure,
    boundary:'Real Binance futures candles + existing historical simulation position summaries. Local live-paper ledger empty. Edge timestamps synthetic.'};
}
