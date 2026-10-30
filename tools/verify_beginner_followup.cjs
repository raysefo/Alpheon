async page => {
 const out='C:/Users/User/.codex/visualizations/2026/10/29/01a187a9-2e68-7712-b49a-0153f4894a56/beginner-experience';
 const ctx=await page.context().browser().newContext({locale:'tr-TR',timezoneId:'Europe/Istanbul',viewport:{width:1440,height:1000}}),p=await ctx.newPage(),checks=[],errors=[];
 p.on('pageerror',e=>errors.push(e.message));
 const check=(name,pass,detail)=>{checks.push({name,passed:!!pass,detail});if(!pass)throw new Error(name+': '+JSON.stringify(detail));};
 let failure;
 try {
  for(const width of [375,414,768,1024,1440]){
   await p.setViewportSize({width,height:1000});await p.goto('http://127.0.0.1:5199/uygulama/toplam-risk');await p.getByTestId('risk-totals').waitFor();
   check('risk-summary-visible-'+width,await p.locator('.risk-coin-summary section').count()===2&&await p.getByTestId('risk-partial').isVisible());
   check('risk-scope-is-optional-'+width,await p.locator('.portfolio-engine:visible').count()===0);
   check('risk-fits-'+width,await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
   const alert=await p.getByTestId('risk-partial').boundingBox(),totals=await p.getByTestId('risk-totals').boundingBox();check('missing-data-warning-before-totals-'+width,alert.y<totals.y);
   if([375,1440].includes(width))await p.screenshot({path:out+'/page-toplam-risk-'+width+'.png',fullPage:true});
   await p.goto('http://127.0.0.1:5199/uygulama/borsa-baglantilari');await p.getByText('Yeni bir Binance test hesabı bağla',{exact:true}).waitFor();
   check('technical-keys-not-required-on-entry-'+width,await p.locator('.connect-card input:visible').count()===0);
   check('connection-fits-'+width,await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));
   if([375,1440].includes(width))await p.screenshot({path:out+'/page-borsa-baglantilari-'+width+'.png',fullPage:true});
  }
  await p.getByText('Yeni bir Binance test hesabı bağla',{exact:true}).click();await p.getByLabel('Testnet API anahtarı',{exact:true}).waitFor();check('technical-setup-remains-available',await p.locator('.connect-card input[type=password]:visible').count()===2);
  const key=p.getByLabel('Testnet API anahtarı',{exact:true});check('credential-input-still-protected',await key.getAttribute('type')==='password'&&await key.getAttribute('autocomplete')==='new-password');
  await p.goto('http://127.0.0.1:5199/uygulama');await p.getByRole('heading',{name:'Genel bakış',exact:true}).waitFor();
  check('dashboard-chart-is-optional',await p.locator('.market-chart-client:visible').count()===0);
  await p.getByText('Coin grafiğini ve sinyal ayrıntılarını incele',{exact:true}).click();await p.locator('.market-chart-client canvas').first().waitFor();
  await p.waitForFunction(()=>document.querySelector('.market-chart-client canvas')?.getBoundingClientRect().width>100);check('chart-resizes-after-opening',true);
  await p.goto('http://127.0.0.1:5199/uygulama/sinyaller');const link=p.locator('.decision-timeline a[href*="symbol="]').first();await link.waitFor();await link.click();await p.waitForURL(u=>u.searchParams.has('symbol'));
  await p.locator('.market-chart-client canvas').first().waitFor();check('signal-link-reveals-target-chart',await p.locator('main > details[open] .market-chart-client').count()>0);
  await p.setViewportSize({width:375,height:812});await p.goto('http://127.0.0.1:5199/uygulama/strateji');await p.getByRole('heading',{name:'Strateji',exact:true}).waitFor();
  const heights=await p.locator('.journey-steps button').evaluateAll(es=>es.map(e=>e.getBoundingClientRect().height));check('step-controls-touch-sized',heights.every(h=>h>=44),heights);
  await p.locator('.app-mobile-menu > summary').click();await p.locator('#app-mobile-menu-nav').getByRole('link',{name:'Kayıtlı oturumlar',exact:true}).click();await p.getByRole('heading',{name:'Kayıtlı oturumlar',exact:true}).waitFor();
  check('mobile-menu-closes-after-navigation',await p.locator('.app-mobile-menu').getAttribute('open')===null);
  check('no-browser-errors',errors.length===0,errors);
 }catch(e){failure=String(e);await p.screenshot({path:out+'/followup-failure.png',fullPage:true}).catch(()=>{});}
 finally{await ctx.close();}
 return {passed:!failure,checks,errors,failure};
}
