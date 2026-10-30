async page => {
 const out='C:/Users/User/.codex/visualizations/2026/10/29/01a187a9-2e68-7712-b49a-0153f4894a56/beginner-experience';
 const base='http://127.0.0.1:5220',api='http://127.0.0.1:5221',checks=[],errors=[];
 const ctx=await page.context().browser().newContext({locale:'tr-TR',timezoneId:'Europe/Istanbul',viewport:{width:1440,height:1000}}),p=await ctx.newPage();
 p.on('pageerror',e=>errors.push(e.message));
 const check=(name,pass,detail)=>{checks.push({name,passed:!!pass,detail});if(!pass)throw new Error(name+': '+JSON.stringify(detail));};
 const post=async(path,data)=>{const r=await ctx.request.post(api+path,{data});if(!r.ok())throw new Error(path+' HTTP '+r.status());return r;};
 const state=async()=>await(await ctx.request.get(api+'/beginner/state')).json();
 const password=()=>p.evaluate(()=> 'Aa!7'+Array.from(crypto.getRandomValues(new Uint8Array(30)),x=>x.toString(16).padStart(2,'0')).join(''));
 const login=async(p,email,secret)=>{await p.goto(base+'/Account/Login');await p.getByLabel('E-posta adresi',{exact:true}).fill(email);await p.getByLabel('Şifre',{exact:true}).fill(secret);await p.getByRole('button',{name:'Giriş yap',exact:true}).click();await p.waitForURL('**/uygulama');};
 const message=pattern=>p.locator('.studio-message').filter({hasText:pattern}).waitFor();
 const save=()=>p.getByRole('button',{name:'Kaydet ve teste geç',exact:true});
 const ack=()=>p.getByRole('checkbox',{name:/Sanal bakiyeyi ve hacim filtresini kontrol ettim/});
 const capital=()=>p.getByLabel('Sanal deneme bakiyesi');
 const history=async()=>{await p.getByRole('button',{name:'Stratejilerim ve testlerim',exact:true}).click();await p.getByRole('heading',{name:'Stratejilerim',exact:true}).waitFor();};
 let failure,finalState,viewerContext;
 try {
  const a=await password(),b=await password();await post('/provision',{tag:'A',password:a});await post('/provision',{tag:'B',password:b});await post('/beginner/setup');await post('/beginner/viewer');
  await login(p,'acceptance-a@example.invalid',a);
  await p.goto(base+'/uygulama/strateji');await p.getByRole('heading',{name:'Strateji',exact:true}).waitFor();
  check('fresh-sql-starts-at-step-one',await p.locator('.builder-card').count()===0);
  await p.getByRole('button',{name:/Daha düşük riskle başla/}).click();await p.getByRole('button',{name:'Bu yaklaşımla devam et',exact:true}).click();await capital().waitFor();
  await p.getByLabel('Coin',{exact:true}).fill('ETH');await p.getByLabel('İşlem para birimi',{exact:true}).fill('USDC');await p.getByRole('button',{name:'Coin ara',exact:true}).click();
  await p.locator('.catalog-results button').filter({hasText:'ETH/USDC'}).click();
  const filters=p.getByText('Coin filtrelerini ve hacim eşiğini değiştir',{exact:true});await filters.click();await p.getByLabel('En düşük ortalama işlem hacmi').fill('500000');await filters.click();
  await ack().check();await p.getByRole('button',{name:'Riskleri ve özeti incele',exact:true}).click();await save().waitFor();
  check('review-displays-saved-currency',(await p.locator('.review-facts').innerText()).includes('5,00 USDC'));
  const meta=p.getByText('Zaman aralığı, piyasa ve işlem yönü',{exact:true});await meta.click();await p.getByLabel('Fiyat kontrol sıklığı').selectOption('1h');await meta.click();await save().click();await message(/gözden geçirip onaylayın/);
  check('changed-timeframe-blocks-save',(await state()).versions.length===0);
  await p.locator('.journey-steps button').nth(1).click();await ack().waitFor();check('changed-timeframe-clears-review',!(await ack().isChecked()));await ack().check();await p.getByRole('button',{name:'Riskleri ve özeti incele',exact:true}).click();await save().waitFor();
  const risk=p.getByLabel('İşlem başına risk (%)');await risk.fill('2.5');await risk.press('Tab');await save().click();await message(/risk|aralık|%/i);check('service-rejects-out-of-range-risk',(await state()).versions.length===0);
  await risk.fill('0.5');await risk.press('Tab');await save().click();await message('Stratejin kaydedildi.');await p.getByRole('button',{name:'Geçmiş verilerle test et',exact:true}).waitFor();
  let s=await state();check('actual-sql-strategy-created',s.definitions.length===1&&s.versions.length===1&&s.snapshots>0);
  const original=s.versions[0],config=JSON.parse(original.canonicalConfigJson);
  check('actual-sql-config-preserved',config.provider==='BINANCE'&&config.quote_asset==='USDC'&&config.risk_per_trade===.005&&config.selected_instruments[0]==='ETH/USDC'&&config.min_quote_volume===500000,config);
  check('save-does-not-start-work',s.runs.length===0&&s.deployments===0&&s.orders===0);
  check('success-feedback-has-correct-state',await p.locator('.studio-message').getAttribute('data-success')==='true');
  await p.getByRole('button',{name:'Geçmiş verilerle test et',exact:true}).click();await message(/kuyruğa alındı/);s=await state();
  check('actual-sql-backtest-enqueued',s.runs.length===1&&s.runs[0].strategyVersionId===original.id);
  check('test-range-preserved',(+new Date(s.runs[0].endAt)-+new Date(s.runs[0].startAt))/86400000===180);
  check('queued-test-cannot-start-paper',await p.getByRole('button',{name:'Sanal denemeyi hazırla',exact:true}).count()===0);
  await p.locator('.journey-steps button').nth(2).click();await save().waitFor();await p.getByLabel('Aynı anda en fazla açık işlem',{exact:true}).fill('3');await save().click();await message('Stratejin kaydedildi.');
  s=await state();check('returning-to-draft-creates-version-not-duplicate',s.definitions.length===1&&s.versions.length===2);
  check('old-evidence-preserved',s.versions[0].configHash===original.configHash&&s.runs[0].strategyVersionId===original.id);
  check('new-version-has-new-setting',JSON.parse(s.versions[1].canonicalConfigJson).max_positions===3);
  await p.getByRole('button',{name:'Geçmiş verilerle test et',exact:true}).click();await message(/kuyruğa alındı/);s=await state();check('new-test-uses-new-version',s.runs.length===2&&s.runs[1].strategyVersionId===s.versions[1].id);
  await post('/beginner/result/blocked');await p.getByRole('button',{name:'Durumu yenile',exact:true}).last().click();await p.getByRole('heading',{name:'Devam etmeden önce test sonucunu incele.',exact:true}).waitFor();
  check('failed-risk-gates-still-block-paper',await p.getByRole('button',{name:'Sanal denemeyi hazırla',exact:true}).count()===0);
  await post('/beginner/result/failed');await p.getByRole('button',{name:'Durumu yenile',exact:true}).last().click();await p.locator('.job-guidance').waitFor();check('failed-test-gives-recovery-action',await p.locator('.job-guidance strong').count()>0);
  await p.screenshot({path:out+'/sql-test-recovery-desktop.png',fullPage:true});
  await p.getByRole('button',{name:'Ayarları düzenle',exact:true}).click();await capital().waitFor();await capital().fill('3000');await capital().press('Tab');await p.waitForFunction(()=>[...document.querySelectorAll('label.toggle-row')].find(e=>e.textContent.includes('Sanal bakiyeyi'))?.querySelector('input')?.checked===false);check('edit-requires-fresh-amount-review',!(await ack().isChecked()));
  await ack().check();await p.getByRole('button',{name:'Riskleri ve özeti incele',exact:true}).click();await save().waitFor();await p.getByRole('button',{name:'Düzenlemeden çık',exact:true}).click();await p.getByRole('heading',{name:'Stratejilerim',exact:true}).waitFor();
  check('cancel-edit-does-not-write',(await state()).versions.length===2);
  await p.reload();await p.getByRole('heading',{name:'Strateji',exact:true}).waitFor();await history();check('reload-preserves-saved-history',await p.getByText('Sermaye koruma stratejim',{exact:true}).count()>0);
  await p.goto(base+'/uygulama/alarmlar');await p.getByRole('heading',{name:'Yeni alarm',exact:true}).waitFor();
  await p.getByLabel('Hangi fiyatta haber verilsin? (USDT)',{exact:true}).fill('150,25');await p.getByRole('button',{name:'Alarm oluştur',exact:true}).click();await p.locator('.alert-row[data-state="Active"]').waitFor();check('alarm-creation-still-works',await p.locator('.alert-row').count()===1);
  await p.locator('.alert-row').getByRole('button',{name:/alarmını düzenle/}).click();await p.getByRole('heading',{name:'Alarmı düzenle',exact:true}).waitFor();await p.getByLabel('Hangi fiyatta haber verilsin? (USDT)',{exact:true}).fill('151,50');await p.getByRole('button',{name:'Değişiklikleri kaydet',exact:true}).click();await p.locator('.alert-row .alert-threshold').filter({hasText:'151,5'}).waitFor();check('alarm-edit-still-works',true);
  await p.reload();await p.locator('.alert-row .alert-threshold').filter({hasText:'151,5'}).waitFor();check('alarm-persists-in-sql',true);
  for(const width of [375,414,768,1024,1440]){await p.setViewportSize({width,height:1000});check('alarms-fit-'+width,await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));if([375,1440].includes(width))await p.screenshot({path:out+'/page-alarmlar-'+width+'.png',fullPage:true});}
  await p.locator('.alert-row').getByRole('button',{name:/alarmını iptal et/}).click();await p.locator('.alert-row[data-state="Cancelled"]').waitFor();check('alarm-cancel-still-works',true);
  const beforeViewer=await state();viewerContext=await page.context().browser().newContext({locale:'tr-TR',timezoneId:'Europe/Istanbul'});const v=await viewerContext.newPage();await login(v,'acceptance-b@example.invalid',b);await v.goto(base+'/uygulama/strateji');await v.getByRole('heading',{name:'Strateji',exact:true}).waitFor();await v.getByRole('button',{name:'Tüm ayarları göster',exact:true}).click();const readonly=v.getByRole('button',{name:'Görüntüleme erişimi',exact:true});await readonly.waitFor();check('viewer-cannot-save',await readonly.isDisabled());
  const afterViewer=await state();check('viewer-inspection-does-not-write',afterViewer.versions.length===beforeViewer.versions.length&&afterViewer.runs.length===beforeViewer.runs.length);
  check('no-orders-or-deployments-created',afterViewer.orders===0&&afterViewer.deployments===0);check('no-browser-page-errors',errors.length===0,errors);finalState=afterViewer;
 }catch(e){failure=String(e);await p.screenshot({path:out+'/sql-failure.png',fullPage:true}).catch(()=>{});}
 finally{await viewerContext?.close();await ctx.close();}
 return {passed:!failure,checks,errors,failure,state:finalState,scope:'Actual SQL, Identity login, workspace roles, catalog snapshot, immutable versions, backtest queue and alarm service. Synthetic catalog and test outcome transitions only; execution workers disabled.'};
}
