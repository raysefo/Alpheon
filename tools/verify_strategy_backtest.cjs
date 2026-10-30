async page => {
 const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/strategy-backtest-evidence';
 const baseline = false;
 const base='http://127.0.0.1:5226', api='http://127.0.0.1:5227', checks=[], errors=[];
 const ctx=await page.context().browser().newContext({locale:'tr-TR',timezoneId:'Europe/Istanbul',viewport:{width:1440,height:1100}}), p=await ctx.newPage();
 p.on('pageerror',e=>errors.push(e.message));
 const check=(name,pass,detail)=>{checks.push({name,passed:!!pass,detail});if(!pass)throw new Error(name+': '+JSON.stringify(detail));};
 const post=async(path,data)=>{const r=await ctx.request.post(api+path,{data});if(!r.ok())throw new Error(path+': '+r.status());return r;};
 const state=async()=>await (await ctx.request.get(api+'/strategy-state')).json();
 const field=text=>p.locator('label.field').filter({has:p.locator('span').filter({hasText:text})}).first();
 const input=text=>field(text).locator('input').first();
 const feedback=()=>p.locator('.studio-message');
 const load=async()=>{await p.goto(base+'/uygulama/strateji');await p.getByRole('heading',{name:'Strateji',exact:true}).waitFor();await p.getByRole('button',{name:'Stratejiyi kaydet',exact:true}).waitFor();};
 let failure, finalState;
 try {
  const password=await p.evaluate(()=>'Aa!7'+Array.from(crypto.getRandomValues(new Uint8Array(30)),x=>x.toString(16).padStart(2,'0')).join(''));
  await post('/provision',{tag:'A',password});await post('/strategy-pro');
  await p.goto(base+'/Account/Login');await p.getByLabel('E-posta adresi',{exact:true}).fill('acceptance-a@example.invalid');await p.getByLabel('Şifre',{exact:true}).fill(password);await p.getByRole('button',{name:'Giriş yap',exact:true}).click();await p.waitForURL('**/uygulama');
  await load();
  await input('Strateji adı').fill('QA ETH USDC');
  await input('Coin / baz varlık').fill('ETH');await input('Kotasyon / settlement varlığı').fill('USDC');
  await p.getByRole('button',{name:'Katalogda ara',exact:true}).click();await p.locator('.catalog-results button').filter({hasText:'ETH/USDC'}).click();
  await input('Asgari ortalama mum hacmi').fill('500000');await input('Asgari ortalama mum hacmi').press('Tab');
  await p.getByRole('button',{name:'Stratejiyi kaydet',exact:true}).click();await feedback().filter({hasText:'gözden geçirip onaylayın'}).waitFor();check('unreviewed-amounts-still-block-save',(await state()).versions.length===0);
  await p.locator('.toggle-row').filter({hasText:'USDC için bakiye'}).getByRole('checkbox').check();
  await p.getByRole('checkbox',{name:'Short',exact:true}).check();await p.getByRole('button',{name:'Stratejiyi kaydet',exact:true}).click();await feedback().filter({hasText:'SHORT yönünü kapatın'}).waitFor();check('spot-short-still-blocked',(await state()).versions.length===0);await p.getByRole('checkbox',{name:'Short',exact:true}).uncheck();
  await p.getByRole('button',{name:'Stratejiyi kaydet',exact:true}).click();await feedback().filter({hasText:'Değişmez strateji sürümü kaydedildi'}).waitFor();
  let s=await state();check('real-sql-strategy-saved',s.versions.length===1);const config=JSON.parse(s.versions[0].canonicalConfigJson);check('saved-settings-preserved',config.quote_asset==='USDC'&&config.max_positions===2&&config.risk_per_trade===0.01&&config.selected_instruments[0]==='ETH/USDC',config);
  if(!baseline)check('new-save-includes-provider',config.provider==='BINANCE');
  await post('/legacy-provider');s=await state();const original=s.versions[0];check('legacy-record-has-no-provider',!('provider' in JSON.parse(original.canonicalConfigJson)));
  await p.getByRole('button',{name:'Backtest oluştur',exact:true}).click();
  if(baseline){
   await feedback().filter({hasText:'Strateji ayarında provider eksik.'}).waitFor();check('baseline-provider-failure-reproduced',(await state()).runs.length===0);
   const risk=await input('İşlem başına risk').boundingBox(),positions=await input('En fazla açık pozisyon').boundingBox();check('baseline-input-misalignment-reproduced',Math.abs(risk.y-positions.y)>4,{risk,positions});
   await p.locator('.builder-card .form-grid').first().screenshot({path:out+'/before-inputs.png'});await feedback().screenshot({path:out+'/before-provider-error.png'});
  } else {
   await feedback().filter({hasText:'Backtest kuyruğa alındı'}).waitFor();s=await state();check('legacy-next-action-enqueues',s.runs.length===1&&s.runs[0].strategyVersionId===original.id,s.runs);
   check('legacy-config-and-hash-unchanged',s.versions[0].configHash===original.configHash&&s.versions[0].canonicalConfigJson===original.canonicalConfigJson);
   check('legacy-binance-boundary-correct',s.runs[0].holdoutBoundaryKey==='BINANCE|SPOT|USDC|USDC'&&s.runs[0].dataSetId.startsWith('binance:spot:USDC'),s.runs[0]);
   check('pro-180-day-range',(+new Date(s.runs[0].endAt)-+new Date(s.runs[0].startAt))/86400000===180);
   check('queued-backtest-cannot-create-paper',await p.getByRole('button',{name:'Paper deployment hazırla',exact:true}).count()===0);
   for(const width of [375,414,768,1024,1440,1920]){
    await p.setViewportSize({width,height:1100});await p.evaluate(()=>document.fonts.ready);
    const geometry=await p.evaluate(()=>{const fields=[...document.querySelectorAll('label.field')];const r=n=>{const e=fields.find(x=>x.querySelector('span')?.textContent===n)?.querySelector('input');const b=e.getBoundingClientRect();return {x:b.x,y:b.y,width:b.width,height:b.height};};return {risk:r('İşlem başına risk'),positions:r('En fazla açık pozisyon'),overflow:document.documentElement.scrollWidth>innerWidth};});
    check('responsive-'+width,!geometry.overflow&&geometry.risk.height>=44&&geometry.positions.height>=44&&(width<768||Math.abs(geometry.risk.y-geometry.positions.y)<=1),geometry);
    if([375,1440,1920].includes(width))await p.locator('.builder-card .form-grid').first().screenshot({path:out+'/inputs-'+width+'.png'});
   }
   await p.setViewportSize({width:1440,height:1100});await input('En fazla açık pozisyon').focus();await input('En fazla açık pozisyon').press('ArrowUp');check('number-keyboard-edit-works',await input('En fazla açık pozisyon').inputValue()==='3');
   await p.getByRole('button',{name:'Uzman modu',exact:false}).click();const a=await input('İşlem başına risk').boundingBox(),b=await input('En fazla açık pozisyon').boundingBox();check('expert-inputs-aligned',Math.abs(a.y-b.y)<=1,{a,b});await p.getByRole('button',{name:'Basit mod',exact:false}).first().click();
   await p.getByRole('button',{name:'Parametreleri düzenle',exact:true}).click();await input('En fazla açık pozisyon').fill('3');await input('En fazla açık pozisyon').press('Tab');
   await p.locator('.toggle-row').filter({hasText:'USDC için bakiye'}).getByRole('checkbox').check();await p.getByRole('button',{name:'Yeni sürümü kaydet',exact:true}).click();await feedback().filter({hasText:'Değişmez strateji sürümü kaydedildi'}).waitFor();s=await state();check('edit-created-version-two',s.versions.length===2&&JSON.parse(s.versions[1].canonicalConfigJson).max_positions===3&&JSON.parse(s.versions[1].canonicalConfigJson).provider==='BINANCE');check('edit-preserved-legacy-version',s.versions[0].configHash===original.configHash&&s.runs[0].strategyVersionId===original.id);
   await p.getByRole('button',{name:'180 günlük backtest oluştur',exact:true}).click();await feedback().filter({hasText:'Backtest kuyruğa alındı'}).waitFor();s=await state();check('strategy-card-queues-version-two',s.runs.length===2&&s.runs[1].strategyVersionId===s.versions[1].id);
   await p.getByRole('button',{name:'180 günlük backtest oluştur',exact:true}).click();await p.getByText('Kuyrukta',{exact:true}).nth(2).waitFor();check('third-overlapping-backtest-accepted',(await state()).runs.length===3);
   await p.getByRole('button',{name:'180 günlük backtest oluştur',exact:true}).click();await feedback().filter({hasText:/3|üç|bütçe|holdout/i}).waitFor();check('fourth-overlapping-backtest-rejected',(await state()).runs.length===3);
   await load();check('reload-preserves-queue',await p.getByText('Kuyrukta',{exact:true}).count()===3);await p.screenshot({path:out+'/after-strategy-desktop.png',fullPage:true});s=await state();check('no-orders-or-deployments-created',s.orders===0&&s.deployments===0);finalState=s;
  }
  check('no-browser-page-errors',errors.length===0,errors);
 }catch(e){failure=String(e);await p.screenshot({path:out+(baseline?'/baseline-failure.png':'/after-failure.png'),fullPage:true}).catch(()=>{});}
 finally{await ctx.close();}
 return {passed:!failure,checks,errors,failure,state:finalState};
}
