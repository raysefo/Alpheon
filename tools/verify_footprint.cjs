// Browser E2E: real saved public trades, mounted production chart, and labelled edge mutations.
async page => {
  const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/market-flow-evidence';
  const context=await page.context().browser().newContext({viewport:{width:1440,height:1200},timezoneId:'Europe/Istanbul'}),p=await context.newPage(),checks=[],errors=[];
  p.on('pageerror',e=>errors.push(e.message));
  const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
  const fp=()=>p.locator('.market-footprint');
  let failure;
  try {
    await p.goto('http://127.0.0.1:5199/akis-dogrulama');await p.waitForFunction(()=>document.querySelector('.market-footprint')?.dataset.state==='ready');
    const snapshot=await (await p.request.get('http://127.0.0.1:5199/flow-evidence/snapshot')).json();
    check('recorded-footprint-visible',await fp().isVisible()&&await fp().getAttribute('data-count')==='6');
    const grouped=await p.evaluate(snapshot=>{
      const root=document.querySelector('.market-chart-client'),fp=root.querySelector('.market-footprint'),step=fp.querySelector('[data-fp-step]'),slider=root.querySelector('[data-control=cursor]'),bad=[];
      let cells=0,totals=0;
      const compare=()=>{
        const delta=Number(step.value),times=JSON.parse(fp.dataset.visibleTimes),cutoff=Number(root.dataset.cutoff);
        if(times.some(t=>t>cutoff))bad.push('future-time');
        for(const t of times) {
          const source=snapshot.flow.find(r=>Date.parse(r.timestamp)/1000===t),reference=new Map();
          for(const l of source.levels) {const price=Math.floor((Number(l.price)+1e-9)/delta)*delta,k=price.toFixed(2),v=reference.get(k)||{buy:0,sell:0};v.buy+=l.buyQuote;v.sell+=l.sellQuote;reference.set(k,v);}
          for(const cell of fp.querySelectorAll(`[data-fp-cell][data-fp-time="${t}"]`)) {
            const key=(Number(cell.dataset.fpPrice)*delta).toFixed(2),v=reference.get(key)||{buy:0,sell:0};
            for(const side of ['buy','sell','delta'])if(Math.abs(Number(cell.dataset[side])-(side==='delta'?v.buy-v.sell:v[side]))>1e-6)bad.push({t,key,side});
            cells++;
          }
          const footer=fp.querySelector(`tfoot [data-fp-time="${t}"]`);
          if(!footer||Math.abs(Number(footer.dataset.buy)-source.buyQuote)>1e-6||Math.abs(Number(footer.dataset.sell)-source.sellQuote)>1e-6)bad.push({t,footer:true});totals++;
        }
      };
      root.querySelector('[data-command=replay]').click();
      for(const value of ['0.01','0.05','0.1','0.5']) {
        step.value=value;step.dispatchEvent(new Event('change',{bubbles:true}));
        for(let i=2;i<snapshot.flow.length;i++) {slider.value=i;slider.dispatchEvent(new Event('input',{bubbles:true}));compare();}
      }
      return {cells,totals,bad:bad.slice(0,10)};
    },snapshot);
    check('all-Replay-prefixes-and-four-group-steps-match-reference',grouped.bad.length===0,grouped);
    await p.getByRole('slider').press('Home');
    check('Replay-start-hides-future',await fp().getAttribute('data-count')==='3'&&await fp().getAttribute('data-eligible')==='3');
    await p.getByRole('button',{name:'Bir mum ilerle'}).click();
    check('Replay-step-adds-one-column',await fp().getAttribute('data-count')==='4');
    await p.getByRole('button',{name:'Oynat',exact:true}).click();await p.waitForFunction(()=>Number(document.querySelector('.market-footprint').dataset.eligible)>4);await p.getByRole('button',{name:'Duraklat',exact:true}).click();
    const paused=await fp().getAttribute('data-cutoff');await p.waitForTimeout(1100);
    check('Replay-pause-stops-footprint',await fp().getAttribute('data-cutoff')===paused);
    await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();await p.getByLabel('Footprint fiyat adımı').selectOption('0.01');
    await p.getByLabel('Footprint sütun sayısı').selectOption('12');
    check('column-selection',await fp().getAttribute('data-count')==='12');
    await p.getByRole('button',{name:'← Önceki',exact:true}).click();
    check('previous-window',JSON.parse(await fp().getAttribute('data-visible-times')).at(-1)===Date.parse(snapshot.flow.at(-13).timestamp)/1000);
    await p.getByRole('button',{name:'Sonraki →',exact:true}).click();
    check('next-window-bounded',await p.getByRole('button',{name:'Sonraki →',exact:true}).isDisabled());
    await p.getByRole('button',{name:'← Önceki',exact:true}).click();await p.getByRole('button',{name:'Son dilimler',exact:true}).click();
    check('latest-window',JSON.parse(await fp().getAttribute('data-visible-times')).at(-1)===Date.parse(snapshot.flow.at(-1).timestamp)/1000);
    await p.getByLabel('Footprint sütun sayısı').selectOption('6');
    const cell=fp().locator('[data-fp-cell]').last();await cell.hover();
    check('hover-shows-cell-values',(await fp().locator('[data-fp-detail]').innerText()).includes('Delta')&&(await fp().locator('[data-fp-detail]').innerText()).includes('Kısmi veri'));
    await fp().locator('[data-fp-cell]').first().focus();await p.keyboard.press('Tab');
    check('keyboard-cell-focus',await fp().locator('[data-fp-cell]:focus').count()===1&&await fp().locator('[data-fp-cell]:focus').evaluate(e=>getComputedStyle(e.parentElement).outlineStyle!=='none'));
    const canvas=p.locator('.market-canvas');
    // A narrow chart window makes its last six bars align with the footprint window.
    await p.getByLabel('Görünür mum',{exact:true}).selectOption('45');
    await canvas.scrollIntoViewIfNeeded();const box=await canvas.boundingBox();
    await p.mouse.move(box.x+box.width*.87,box.y+box.height*.12);
    const cross=await fp().evaluate(e=>({time:e.dataset.highlightTime,price:e.dataset.highlightPrice,columns:e.querySelectorAll('thead .fp-time').length,rows:e.querySelectorAll('tbody .fp-price').length}));
    check('chart-crosshair-highlights-footprint-column-and-price',cross.columns===1&&cross.rows===1&&cross.time!==''&&cross.price!=='',cross);
    await p.getByRole('button',{name:'Footprint',exact:true}).click();check('toggle-off',!(await fp().isVisible()));
    await p.getByRole('button',{name:'Footprint',exact:true}).click();check('toggle-on',await fp().isVisible());
    await fp().scrollIntoViewIfNeeded();await fp().locator('.footprint-scroll').evaluate(e=>e.scrollLeft=0);await fp().screenshot({path:out+'/footprint-desktop.png'});
    await p.setViewportSize({width:390,height:1100});await fp().scrollIntoViewIfNeeded();
    const mobile=await fp().evaluate(e=>({pageOverflow:document.documentElement.scrollWidth-innerWidth,internal:e.querySelector('.footprint-scroll').scrollWidth>e.querySelector('.footprint-scroll').clientWidth,targets:[...e.querySelectorAll('button,select')].map(e=>({width:e.getBoundingClientRect().width,height:e.getBoundingClientRect().height}))}));
    check('mobile-internal-scroll-and-44px-targets',mobile.pageOverflow<=0&&mobile.internal&&mobile.targets.every(r=>r.width>=44&&r.height>=44),mobile);
    await fp().locator('.footprint-scroll').evaluate(e=>e.scrollLeft=120);check('mobile-horizontal-scroll',await fp().locator('.footprint-scroll').evaluate(e=>e.scrollLeft)>0);
    await fp().screenshot({path:out+'/footprint-mobile.png'});
    await p.screenshot({path:out+'/footprint-mobile-context.png',fullPage:true});
    const edges=await p.evaluate(async snapshot=>{
      const {create}=await import('/Components/MarketChart.razor.js'),host=document.createElement('div');host.style.width='900px';document.body.append(host);
      const base={symbol:'SOLUSDT',asset:'USDT',candles:snapshot.candles.map(c=>({...c,time:Date.parse(c.timestamp)/1000})),flow:snapshot.flow.map(f=>({...f,time:Date.parse(f.timestamp)/1000})),trades:[],positions:[]};
      const widget=create(host,base),fp=host.querySelector('.market-footprint');
      const boundary=structuredClone(base);for(const bar of boundary.flow){bar.levels=[{price:101.8,buyQuote:bar.buyQuote/2,sellQuote:bar.sellQuote/2},{price:101.85,buyQuote:bar.buyQuote/2,sellQuote:bar.sellQuote/2}];}
      widget.update(boundary);const step=fp.querySelector('[data-fp-step]');step.value='0.05';step.dispatchEvent(new Event('change',{bubbles:true}));
      const bounds=[...fp.querySelectorAll('tbody tr')].map(e=>Number(e.dataset.fpPrice)*.05).sort();
      const before=fp.querySelector('tfoot td').dataset.buy,updated=structuredClone(boundary);const latest=updated.flow.at(-1);latest.buyQuote+=123;latest.levels[0].buyQuote+=123;widget.update(updated);
      const last=fp.querySelector('tfoot td:last-child'),sameBar=Math.abs(Number(last.dataset.buy)-latest.buyQuote)<1e-6;
      const focusCell=fp.querySelector('[data-fp-cell]');focusCell.focus();const focused=focusCell.dataset.fpTime;widget.update(updated);const focusKept=document.activeElement?.dataset.fpTime===focused;
      const invalid=structuredClone(base);invalid.flow.at(-1).levels[0].buyQuote+=123;widget.update(invalid);const invalidState={state:fp.dataset.state,cells:fp.querySelectorAll('[data-fp-cell]').length,message:fp.querySelector('[data-fp-range]').textContent};
      const malformed=[];
      for(const mutate of [l=>l.price=0,l=>l.price=NaN,l=>l.buyQuote=-1,l=>l.sellQuote=Infinity]){const bad=structuredClone(base);mutate(bad.flow.at(-1).levels[0]);widget.update(bad);malformed.push(fp.dataset.state==='invalid'&&fp.querySelectorAll('[data-fp-cell]').length===0);}
      const dense=structuredClone(base);for(const bar of dense.flow)bar.levels=Array.from({length:121},(_,i)=>({price:100+i/100,buyQuote:bar.buyQuote/121,sellQuote:bar.sellQuote/121}));
      step.value='0.01';widget.update(dense);const denseGuard=fp.querySelectorAll('[data-fp-cell]').length===0&&fp.querySelector('[data-fp-range]').textContent.includes('fiyat adımını büyütün');
      step.value='0.5';step.dispatchEvent(new Event('change',{bubbles:true}));const denseRecovery=fp.querySelectorAll('[data-fp-cell]').length>0;
      const legacy=structuredClone(base);legacy.flow.forEach(f=>delete f.levels);widget.update(legacy);const legacyHidden=fp.hidden&&fp.querySelectorAll('[data-fp-cell]').length===0;
      widget.update({...base,symbol:'BTCUSDT',candles:[],flow:[]});const empty=fp.hidden&&fp.querySelectorAll('[data-fp-cell]').length===0;
      widget.dispose();host.remove();return {bounds,sameBar,focusKept,invalidState,legacyHidden,empty,before,malformed,denseGuard,denseRecovery};
    },snapshot);
    check('exact-price-group-boundaries',edges.bounds.length===2&&Math.abs(edges.bounds[0]-101.8)<1e-8&&Math.abs(edges.bounds[1]-101.85)<1e-8,edges.bounds);
    check('same-bar-update-refreshes-levels',edges.sameBar);
    check('live-update-preserves-cell-focus',edges.focusKept);
    check('invalid-total-clears-cells-and-explains',edges.invalidState.state==='invalid'&&edges.invalidState.cells===0&&edges.invalidState.message.includes('uyuşmuyor'),edges.invalidState);
    check('invalid-price-and-volume-clear-stale-cells',edges.malformed.every(Boolean),edges.malformed);
    check('dense-levels-explain-and-recover-with-larger-step',edges.denseGuard&&edges.denseRecovery);
    check('legacy-missing-levels-hidden',edges.legacyHidden);check('empty-symbol-change-clears',edges.empty);
    check('no-browser-errors',errors.length===0,errors);
  }catch(e){failure=e.message;await p.screenshot({path:out+'/footprint-failure.png',fullPage:true}).catch(()=>{});}
  await context.close();return {passed:!failure,checks,errors,failure,boundary:'Saved real public SOLUSDT trades; malformed/empty/boundary/same-bar cases are explicit browser mutations'};
}
