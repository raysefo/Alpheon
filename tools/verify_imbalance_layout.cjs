// Native hover + table geometry with actual stacked cells at 4 column counts x 5 viewports.
async page => {
 const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/imbalance-evidence';
 const context=await page.context().browser().newContext({viewport:{width:1440,height:1800},timezoneId:'Europe/Istanbul'}),p=await context.newPage(),checks=[],errors=[];
 p.on('pageerror',e=>errors.push(e.message));const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};let failure;
 try{
  await p.goto('http://127.0.0.1:5199/akis-dogrulama');await p.waitForFunction(()=>document.querySelector('.market-footprint')?.dataset.state==='ready');
  const reference=await(await p.request.get('http://127.0.0.1:5199/imbalance-evidence/reference')).json(),sample=reference.cases.find(c=>c.step==='0.01'&&c.threshold==='3').rows.find(r=>r.levels.some(l=>Object.values(l.comparison).some(v=>v.stack>=3)));
  await p.getByRole('button',{name:'Replay',exact:true}).click();await p.getByRole('slider').fill(String(Math.max(11,reference.times.indexOf(sample.time))));const fp=p.locator('.market-footprint');
  for(const width of [375,414,768,1024,1440]){
   await p.setViewportSize({width,height:1800});const matrix=[];
   for(const columns of ['4','6','8','12']){
    await p.getByLabel('Footprint sütun sayısı').selectOption(columns);await fp.locator('[data-fp-cell]:has(.fp-stacked)').last().hover();
    matrix.push(await fp.evaluate(e=>{const h=e.querySelector('thead .fp-time'),r=h.getBoundingClientRect(),cells=[...e.querySelectorAll('tbody .fp-time,tfoot .fp-time')];return{columns:e.querySelector('[data-fp-columns]').value,actualColumns:e.querySelectorAll('thead th[data-fp-time]').length,targets:cells.length,drift:Math.max(0,...cells.flatMap(c=>{const b=c.getBoundingClientRect();return[Math.abs(b.left-r.left),Math.abs(b.right-r.right)];})),badInnerBorders:[...e.querySelectorAll('[data-fp-cell]')].some(c=>getComputedStyle(c).boxShadow!=='none'),overflow:document.documentElement.scrollWidth-innerWidth};}));
   }
   check('stacked-column-edges-at-width-'+width,matrix.every(r=>r.actualColumns===Number(r.columns)&&r.targets>1&&r.drift<=.5&&!r.badInnerBorders&&r.overflow<=0),matrix);
  }
  await p.getByLabel('Footprint sütun sayısı').selectOption('4');const target=fp.locator('[data-fp-cell]:has(.fp-stacked)').last();await target.scrollIntoViewIfNeeded();
  await fp.evaluate(e=>e.scrollIntoView({block:'center',behavior:'instant'}));await p.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))));const box=await target.boundingBox();await p.mouse.move(box.x+box.width/2,box.y+box.height/2);
  const detail=await fp.locator('[data-fp-detail]').innerText();check('stacked-hover-displays-ratio-and-run',detail.includes('Eşik karşılandı')&&detail.includes('bitişik seviye'),detail);await fp.screenshot({path:out+'/imbalance-detail-desktop.png'});
  check('no-browser-errors',errors.length===0,errors);
 }catch(e){failure=e.message;await p.screenshot({path:out+'/layout-failure.png',fullPage:true}).catch(()=>{});}
 await context.close();return{passed:!failure,checks,errors,failure,boundary:'Saved genuine trades in local production chart; 20 geometry configurations with native hover on a stacked cell. No new capture or deployment.'};
}
