async page => {
 const ctx=await page.context().browser().newContext({locale:'tr-TR',timezoneId:'Europe/Istanbul'}),p=await ctx.newPage(),checks=[];
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};let failure;
 try {
  for(const width of [375,414,768,1024,1440]){
   await p.setViewportSize({width,height:1000});await p.goto('http://127.0.0.1:5199/uygulama/strateji');await p.getByRole('button',{name:/Daha düşük riskle başla/}).click();await p.getByRole('button',{name:'Bu yaklaşımla devam et',exact:true}).click();await p.getByLabel('Sanal deneme bakiyesi').waitFor();
   let fields=await p.locator('.builder-card input:visible:not([type=checkbox]),.builder-card select:visible').evaluateAll(es=>es.map(e=>({font:parseFloat(getComputedStyle(e).fontSize),height:e.getBoundingClientRect().height})));
   check('coin-step-readable-controls-'+width,fields.length>=3&&fields.every(f=>f.font>=16&&f.height>=44),fields);
   check('coin-step-fits-'+width,await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
   await p.getByRole('button',{name:'Coin ara',exact:true}).click();await p.locator('.catalog-results button').first().click();await p.getByRole('checkbox',{name:/Sanal bakiyeyi ve hacim filtresini kontrol ettim/}).check();await p.getByRole('button',{name:'Riskleri ve özeti incele',exact:true}).click();await p.locator('.strategy-review').waitFor();
   fields=await p.locator('.builder-card input:visible:not([type=checkbox]),.builder-card select:visible').evaluateAll(es=>es.map(e=>({font:parseFloat(getComputedStyle(e).fontSize),height:e.getBoundingClientRect().height})));
   check('risk-step-readable-controls-'+width,fields.every(f=>f.font>=16&&f.height>=44),fields);
   check('risk-step-fits-'+width,await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
  }
 }catch(e){failure=String(e);}finally{await ctx.close();}return {passed:!failure,checks,failure};
}
