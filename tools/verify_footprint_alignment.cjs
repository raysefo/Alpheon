// E2E failure cases: header/body/footer edges differ; focus loses its visible outline;
// horizontal/vertical scroll separates sticky column edges; column-count/viewport changes drift.
async page => {
  const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/market-flow-evidence';
  const context=await page.context().browser().newContext({viewport:{width:1440,height:1100}}),p=await context.newPage(),checks=[],errors=[];
  p.on('pageerror',e=>errors.push(e.message));
  const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
  const fp=p.locator('.market-footprint');let failure;
  const measure=()=>fp.evaluate(e=>{
    const header=e.querySelector('thead .fp-time'),bounds=header?.getBoundingClientRect();
    const targets=[...e.querySelectorAll('tbody .fp-time,tfoot .fp-time')];
    return {header:bounds?{left:bounds.left,right:bounds.right}:null,count:targets.length,
      maxDrift:bounds?Math.max(0,...targets.flatMap(t=>{const r=t.getBoundingClientRect();return [Math.abs(r.left-bounds.left),Math.abs(r.right-bounds.right)];})):Infinity,
      outerCells:targets.every(t=>t.tagName==='TD'),innerShadows:[...e.querySelectorAll('[data-fp-cell]')].some(t=>getComputedStyle(t).boxShadow!=='none')};
  });
  try {
    await p.goto('http://127.0.0.1:5199/akis-dogrulama');await p.waitForFunction(()=>document.querySelector('.market-footprint')?.dataset.state==='ready');
    for(const count of ['4','6','8','12']) {
      await p.getByLabel('Footprint sütun sayısı').selectOption(count);await fp.locator('[data-fp-cell]').nth(1).hover();
      const m=await measure();check('aligned-header-body-footer-'+count,m.count>1&&m.outerCells&&m.maxDrift<=.5&&!m.innerShadows,m);
    }
    await p.getByLabel('Footprint sütun sayısı').selectOption('6');
    for(const width of [390,768,1440,1920]) {
      await p.setViewportSize({width,height:1100});await fp.locator('[data-fp-cell]').nth(1).hover();
      const m=await measure();check('aligned-at-width-'+width,m.maxDrift<=.5&&await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth),m);
    }
    await p.setViewportSize({width:1440,height:1100});await fp.locator('[data-fp-cell]').nth(1).focus();await p.keyboard.press('Tab');
    const focus=await fp.locator('[data-fp-cell]:focus').evaluate(e=>({visible:getComputedStyle(e.parentElement).outlineStyle!=='none',width:e.getBoundingClientRect().width,height:e.getBoundingClientRect().height}));
    check('keyboard-focus-visible-on-outer-cell',focus.visible&&focus.width>=44&&focus.height>=44,focus);
    await fp.locator('.footprint-scroll').evaluate(e=>{e.scrollLeft=100;e.scrollTop=120;});
    const scrolled=await measure();check('sticky-header-and-footer-remain-aligned',scrolled.maxDrift<=.5,scrolled);
    await p.setViewportSize({width:1920,height:1100});await p.evaluate(()=>document.activeElement?.blur());
    await fp.locator('.footprint-scroll').evaluate(e=>{e.scrollLeft=0;e.scrollTop=0;});await fp.locator('[data-fp-cell]').nth(1).hover();
    await fp.screenshot({path:out+'/footprint-alignment-desktop.png'});
    await p.setViewportSize({width:390,height:1100});await fp.locator('[data-fp-cell]').nth(1).focus();await p.keyboard.press('Tab');await fp.screenshot({path:out+'/footprint-alignment-mobile.png'});
    check('no-browser-errors',errors.length===0,errors);
  }catch(e){failure=e.message;await p.screenshot({path:out+'/footprint-alignment-failure.png',fullPage:true}).catch(()=>{});}
  await context.close();return {passed:!failure,checks,errors,failure,boundary:'Production footprint and scoped CSS in local Blazor preview with saved genuine public trades; geometry and interaction E2E.'};
}
