// Production chart in Blazor. Real public trades + independent Python Decimal reference.
async page => {
  const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/volume-profile-evidence';
  const context=await page.context().browser().newContext({viewport:{width:1440,height:1200},timezoneId:'Europe/Istanbul'}),p=await context.newPage(),checks=[],errors=[];
  p.on('pageerror',e=>errors.push(e.message));
  const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
  const profile=()=>p.locator('.market-profile'),state=async()=>{await p.evaluate(async()=>{await new Promise(requestAnimationFrame);await new Promise(requestAnimationFrame);});return await profile().evaluate(e=>({...e.dataset}));};
  let failure;
  try {
    await p.goto('http://127.0.0.1:5199/akis-dogrulama');await p.waitForFunction(()=>document.querySelector('.market-profile')?.dataset.state==='ready');
    const reference=await (await p.request.get('http://127.0.0.1:5199/volume-profile-evidence/reference')).json();
    const snapshot=await (await p.request.get('http://127.0.0.1:5199/flow-evidence/snapshot')).json();
    check('genuine-recorded-profile-visible',(await state()).count==='63'&&(await state()).partial==='true'&&await p.getByRole('button',{name:'Hacim Profili',exact:true}).isVisible());
    const parity=await p.evaluate(async reference=>{
      const root=document.querySelector('.market-chart-client'),vp=root.querySelector('.market-profile'),slider=root.querySelector('[data-control=cursor]'),mode=vp.querySelector('[data-vp-mode]'),step=vp.querySelector('[data-vp-step]'),start=vp.querySelector('[data-vp-start]'),end=vp.querySelector('[data-vp-end]');
      const set=(e,value,event='change')=>{e.value=String(value);e.dispatchEvent(new Event(event,{bubbles:true}));};
      const bad=[];let rows=0,widths=0;
      root.querySelector('[data-command=replay]').click();
      for(const item of reference.cases){
        set(slider,item.last,'input');await new Promise(requestAnimationFrame);await new Promise(requestAnimationFrame);set(mode,item.first===0?'visible':'fixed');set(step,item.step);
        if(item.first!==0){set(start,start.options[0].value);set(end,item.toTime);set(start,item.fromTime);}
        for(const key of ['buy','sell','total','delta','poc','val','vah','areaVolume','coverage'])if(Math.abs(Number(vp.dataset[key])-Number(item[key]))>1e-6)bad.push({case:[item.step,item.first,item.last],key,actual:vp.dataset[key],expected:item[key]});
        if(vp.dataset.state!=='ready'||Number(vp.dataset.count)!==item.count||Number(vp.dataset.from)!==item.fromTime||Number(vp.dataset.to)!==item.toTime||Number(vp.dataset.to)>Number(root.dataset.cutoff))bad.push({range:[item.step,item.first,item.last],actual:{...vp.dataset}});
        const actual=[...vp.querySelectorAll('[data-vp-price]')];if(actual.length!==item.rows.length)bad.push('row-count');
        const max=Math.max(...item.rows.map(r=>Number(r.total)));
        for(const row of actual){const expected=item.rows.find(r=>Math.abs(Number(r.price)-Number(row.dataset.vpPrice))<1e-8);if(!expected){bad.push('extra-price');continue;}
          for(const key of ['buy','sell','total','delta','upper'])if(Math.abs(Number(row.dataset[key])-Number(expected[key]))>1e-6)bad.push({key,price:expected.price});
          if(row.dataset.poc!==String(expected.poc)||row.dataset.area!==String(expected.area))bad.push('area-membership');
          for(const side of ['buy','sell']){const width=parseFloat(row.querySelector('.vp-'+side).style.width);if(Math.abs(width-Number(expected[side])/max*100)>1e-4)bad.push('bar-width');widths++;}
          rows++;
        }
      }
      return {profiles:reference.cases.length,rows,widths,bad:bad.slice(0,10)};
    },reference);
    check('all-264-profiles-POC-VA-and-row-totals-match-Decimal',parity.bad.length===0,parity);
    await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();await p.getByLabel('Hacim profili aralığı').selectOption('visible');await p.getByLabel('Hacim profili fiyat adımı').selectOption('0.01');
    await p.getByLabel('Görünür mum',{exact:true}).selectOption('45');
    check('visible-window-selects-45-bars',(await state()).count==='45'&&(await state()).from===String(Date.parse(snapshot.flow[18].timestamp)/1000));
    await p.getByRole('button',{name:'Daha eski mumları göster'}).click();
    check('older-pan-updates-profile',(await state()).from===String(Date.parse(snapshot.flow[0].timestamp)/1000));
    const canvas=p.locator('.market-canvas');await canvas.scrollIntoViewIfNeeded();let box=await canvas.boundingBox();await p.mouse.move(box.x+box.width*.45,box.y+box.height*.2);
    const beforeZoom=await state();await p.mouse.wheel(0,-420);await p.waitForFunction(before=>Number(document.querySelector('.market-profile').dataset.count)<Number(before),beforeZoom.count);
    check('mouse-zoom-updates-profile',Number((await state()).count)<Number(beforeZoom.count),{before:beforeZoom.count,after:(await state()).count});
    const beforePan=await state();await p.mouse.move(box.x+box.width*.6,box.y+box.height*.2);await p.mouse.down();await p.mouse.move(box.x+box.width*.3,box.y+box.height*.2,{steps:12});await p.mouse.up();
    await p.waitForFunction(before=>document.querySelector('.market-profile').dataset.from!==before,beforePan.from);
    check('mouse-pan-updates-time-range',(await state()).from!==beforePan.from);
    await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();await p.getByLabel('Hacim profili aralığı').selectOption('fixed');
    const times=snapshot.flow.map(f=>String(Date.parse(f.timestamp)/1000));
    await p.getByLabel('Hacim profili başlangıç',{exact:true}).selectOption(times[0]);await p.getByLabel('Hacim profili bitiş',{exact:true}).selectOption(times[21]);await p.getByLabel('Hacim profili başlangıç',{exact:true}).selectOption(times[7]);
    const fixed=await state();await p.getByRole('button',{name:'Daha eski mumları göster'}).click();
    check('fixed-range-survives-chart-pan',(await state()).from===fixed.from&&(await state()).to===fixed.to&&(await state()).total===fixed.total);
    await p.getByLabel('Hacim profili başlangıç',{exact:true}).selectOption(times[50]);check('reversed-boundaries-become-one-bar',(await state()).count==='1'&&(await state()).from===times[50]&&(await state()).to===times[50]);
    await p.getByLabel('Hacim profili bitiş',{exact:true}).selectOption(times[62]);
    await p.getByRole('button',{name:'Replay',exact:true}).click();await p.getByRole('slider').press('Home');
    check('fixed-start-after-Replay-is-empty',(await state()).state==='empty'&&await profile().locator('[data-vp-price]').count()===0&&await p.locator('.market-chart-client').getAttribute('data-profile-lines')==='0');
    await p.getByRole('slider').fill('55');
    check('fixed-end-clamped-to-Replay',(await state()).count==='6'&&(await state()).to===times[55]&&(await profile().locator('[data-vp-range]').innerText()).includes('Replay sınırında'));
    await p.getByLabel('Hacim profili aralığı').selectOption('visible');await p.getByRole('slider').press('Home');await p.getByRole('button',{name:'Bir mum ilerle'}).click();
    await p.waitForFunction(time=>document.querySelector('.market-profile').dataset.to===time,times[3]);
    check('Replay-step-advances-visible-profile',(await state()).count==='3'&&(await state()).to===times[3]);
    await p.getByRole('button',{name:'Oynat',exact:true}).click();await p.waitForFunction(time=>Number(document.querySelector('.market-profile').dataset.to)>Number(time),times[3]);await p.getByRole('button',{name:'Duraklat',exact:true}).click();const paused=(await state()).to;await p.waitForTimeout(1100);
    check('Replay-pause-stops-profile',(await state()).to===paused);
    await p.getByRole('button',{name:'Son verilere dön',exact:true}).click();
    const row=profile().locator('[data-poc=true]');await row.hover();check('hover-price-buy-sell-delta',(await profile().locator('[data-vp-detail]').innerText()).includes('Delta')&&(await profile().locator('[data-vp-detail]').innerText()).includes('POC'));
    await profile().locator('[data-vp-price]').first().focus();await p.keyboard.press('Tab');check('keyboard-visible-row-focus',await profile().locator('[data-vp-price]:focus').count()===1&&await profile().locator('[data-vp-price]:focus').evaluate(e=>getComputedStyle(e).outlineStyle!=='none'));
    check('profile-lines-on-chart',Number(await p.locator('.market-chart-client').getAttribute('data-profile-lines'))>=2);
    await p.getByRole('button',{name:'Hacim Profili',exact:true}).click();check('toggle-off-clears-profile-lines',!(await profile().isVisible())&&await p.locator('.market-chart-client').getAttribute('data-profile-lines')==='0');
    await p.getByRole('button',{name:'Hacim Profili',exact:true}).click();check('toggle-on-restores-profile',await profile().isVisible()&&(await state()).state==='ready');
    await canvas.scrollIntoViewIfNeeded();await canvas.screenshot({path:out+'/profile-chart-levels.png'});
    await profile().scrollIntoViewIfNeeded();await profile().locator('.profile-rows').evaluate(e=>e.scrollTop=0);await profile().screenshot({path:out+'/profile-desktop.png'});
    const responsive=[];
    for(const width of [375,414,768,1024,1440]){
      await p.setViewportSize({width,height:1200});await profile().scrollIntoViewIfNeeded();
      responsive.push(await profile().evaluate(e=>({width:innerWidth,overflow:document.documentElement.scrollWidth-innerWidth,targets:[...e.querySelectorAll('button,select,summary')].filter(e=>e.getBoundingClientRect().height>0).map(e=>({w:e.getBoundingClientRect().width,h:e.getBoundingClientRect().height}))})));
      if(width===375)await profile().screenshot({path:out+'/profile-mobile.png'});
    }
    check('five-responsive-widths-and-44px-targets',responsive.every(r=>r.overflow<=0&&r.targets.every(t=>t.w>=44&&t.h>=44)),responsive.map(r=>({width:r.width,overflow:r.overflow,targets:r.targets.length,minW:Math.min(...r.targets.map(t=>t.w)),minH:Math.min(...r.targets.map(t=>t.h))})));
    const edges=await p.evaluate(async snapshot=>{
      const {create}=await import('/Components/MarketChart.razor.js'),host=document.createElement('div');host.style.width='900px';document.body.append(host);
      const base={symbol:'SOLUSDT',asset:'USDT',candles:snapshot.candles.map(c=>({...c,time:Date.parse(c.timestamp)/1000})),flow:snapshot.flow.map(f=>({...f,time:Date.parse(f.timestamp)/1000})),trades:[],positions:[]};
      const widget=create(host,base),vp=host.querySelector('.market-profile'),state=()=>({...vp.dataset}),step=vp.querySelector('[data-vp-step]');
      const settle=async()=>{await new Promise(requestAnimationFrame);await new Promise(requestAnimationFrame);};
      const update=async value=>{widget.update(value);await settle();};await settle();
      const custom=levels=>{const data=structuredClone(base);data.candles=data.candles.slice(0,3);data.flow=data.flow.slice(0,3).map(r=>({...r,partial:false,levels,buyQuote:levels.reduce((n,l)=>n+l.buyQuote,0),sellQuote:levels.reduce((n,l)=>n+l.sellQuote,0)}));return data;};
      const level=(price,buyQuote,sellQuote=0)=>({price,buyQuote,sellQuote});
      await update(custom([level(100,50),level(100.02,50)]));const tiePOC=state();
      await update(custom([level(100,50),level(100.01,100),level(100.02,50)]));const tieNeighbor=state();
      await update(custom([level(100,15),level(100.01,70),level(100.02,15)]));const exact70=state();
      await update(custom([level(100,100)]));const single=state();
      await update(custom([level(100,0)]));const zero={...state(),lines:host.dataset.profileLines,cells:vp.querySelectorAll('[data-vp-price]').length};
      const gap=custom([level(100,50)]);gap.candles[2].time+=5;gap.flow[2].time+=5;await update(gap);const gapPartial=state().partial;
      step.value='0.05';step.dispatchEvent(new Event('change',{bubbles:true}));await update(custom([level(101.8,50),level(101.85,50)]));const boundaries=[...vp.querySelectorAll('[data-vp-price]')].map(r=>r.dataset.vpPrice);
      step.value='0.01';await update(custom([level(100,50),level(101.21,50)]));const dense={...state(),message:vp.querySelector('[data-vp-range]').textContent};step.value='0.5';step.dispatchEvent(new Event('change',{bubbles:true}));const recovery=state();
      const invalid=[];for(const mutate of [l=>l.price=0,l=>l.price=NaN,l=>l.buyQuote=-1,l=>l.sellQuote=Infinity,l=>l.buyQuote+=123]){const data=structuredClone(base);mutate(data.flow[0].levels[0]);await update(data);invalid.push({state:vp.dataset.state,cells:vp.querySelectorAll('[data-vp-price]').length,lines:host.dataset.profileLines});}
      const missing=structuredClone(base);missing.flow[0].levels=null;await update(missing);const missingState=state();
      const legacy=structuredClone(base);legacy.flow.forEach(r=>delete r.levels);await update(legacy);const legacyHidden=vp.hidden&&host.querySelector('[data-study=profile]').hidden;
      await update(base);const slider=host.querySelector('[data-control=cursor]');host.querySelector('[data-command=replay]').click();slider.value='5';slider.dispatchEvent(new Event('input',{bubbles:true}));await settle();const past=state();const future=structuredClone(base);for(const r of future.flow.slice(6)){r.buyQuote+=999;r.levels[0].buyQuote+=999;}await update(future);const unchanged=state();
      await update(base);host.querySelector('[data-command=reset]').click();await settle();const liveBefore=state();const sameBar=structuredClone(base),latest=sameBar.flow.at(-1);latest.buyQuote+=123;latest.levels[0].buyQuote+=123;await update(sameBar);const liveAfter=state();
      const focused=vp.querySelector('[data-vp-price]');focused.focus();const focusPrice=focused.dataset.vpPrice;await update(sameBar);const focusKept=document.activeElement.dataset.vpPrice===focusPrice;
      const mode=vp.querySelector('[data-vp-mode]');mode.value='fixed';mode.dispatchEvent(new Event('change',{bubbles:true}));await update({...base,symbol:'OTHER'});const symbolReset=state().mode==='visible';
      await update({...base,candles:[],flow:[]});const empty={hidden:vp.hidden,cells:vp.querySelectorAll('[data-vp-price]').length,lines:host.dataset.profileLines};
      widget.dispose();const disposed=vp.dataset.state;host.remove();return {tiePOC,tieNeighbor,exact70,single,zero,boundaries,dense,recovery,invalid,missingState,legacyHidden,past,unchanged,liveBefore,liveAfter,focusKept,symbolReset,empty,disposed,gapPartial};
    },snapshot);
    check('equal-POC-picks-lower-price',edges.tiePOC.poc==='100'&&edges.tiePOC.val==='100'&&edges.tiePOC.vah==='100.03',edges.tiePOC);
    check('equal-neighbors-expand-lower-first',edges.tieNeighbor.poc==='100.01'&&edges.tieNeighbor.val==='100'&&edges.tieNeighbor.vah==='100.02',edges.tieNeighbor);
    check('exact-70-percent-stops',edges.exact70.val==='100.01'&&edges.exact70.vah==='100.02'&&Math.abs(Number(edges.exact70.coverage)-.7)<1e-10,edges.exact70);
    check('single-price-profile',edges.single.poc==='100'&&edges.single.val==='100'&&edges.single.vah==='100.01'&&edges.single.coverage==='1');
    check('zero-volume-no-invented-POC',edges.zero.state==='zero'&&edges.zero.poc===''&&edges.zero.lines==='0'&&edges.zero.cells===0);
    check('missing-time-bucket-marked-partial',edges.gapPartial==='true');
    check('exact-group-boundaries',edges.boundaries.includes('101.8')&&edges.boundaries.includes('101.85')&&edges.boundaries.length===2,edges.boundaries);
    check('dense-profile-explains-and-recovers',edges.dense.state==='limited'&&edges.dense.message.includes('adımını büyütün')&&edges.recovery.state==='ready');
    check('invalid-levels-clear-profile-and-lines',edges.invalid.every(r=>r.state==='invalid'&&r.cells===0&&r.lines==='0'),edges.invalid);
    check('missing-levels-explained',edges.missingState.state==='invalid');check('legacy-levels-hidden',edges.legacyHidden);
    check('future-volume-cannot-change-Replay-profile',edges.past.count==='6'&&edges.past.total===edges.unchanged.total&&edges.past.poc===edges.unchanged.poc&&edges.past.areaVolume===edges.unchanged.areaVolume);
    check('same-bar-refreshes-profile',Math.abs(Number(edges.liveAfter.total)-Number(edges.liveBefore.total)-123)<1e-6);
    check('same-bar-keeps-keyboard-focus',edges.focusKept);check('symbol-change-resets-selection',edges.symbolReset);
    check('empty-data-clears-profile-and-lines',edges.empty.hidden&&edges.empty.cells===0&&edges.empty.lines==='0');check('dispose-clears-profile',edges.disposed==='disposed');
    check('no-browser-errors',errors.length===0,errors);
  }catch(e){failure=e.message;await p.screenshot({path:out+'/failure.png',fullPage:true}).catch(()=>{});}
  await context.close();return {passed:!failure,checks,errors,failure,boundary:'Real saved public SOLUSDT trades in the production component and Blazor preview; edge mutations explicitly synthetic. No orders or production deployment.'};
}
