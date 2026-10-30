async page => {
 const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/alarm-management-20261028',base='http://127.0.0.1:5224',api='http://127.0.0.1:5225';
 const ctx=await page.context().browser().newContext({viewport:{width:1440,height:1100},timezoneId:'Europe/Istanbul'}),checks=[],errors=[];let p=await ctx.newPage(),chart,failure;
 p.on('pageerror',e=>errors.push(e.message));
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
 const post=async(path,data={})=>{const r=await ctx.request.post(api+path,{data});if(!r.ok())throw new Error(path+':'+r.status()+':'+await r.text());const t=await r.text();return t?JSON.parse(t):null;};
 const state=async()=>(await ctx.request.get(api+'/state')).json();
 const until=async(fn,timeout=20000)=>{const end=Date.now()+timeout;while(Date.now()<end){const v=await fn();if(v)return v;await new Promise(r=>setTimeout(r,80));}throw new Error('Condition timeout');};
 const row=id=>p.locator(`[data-alert-id="${id}"]`),form=()=>p.getByTestId('alert-editor');
 const field=()=>form().getByLabel('Eşik fiyatı (USDT)',{exact:true}),direction=()=>form().getByLabel('Tetikleme yönü'),telegram=()=>form().getByLabel("Telegram'a da gönder",{exact:true});
 const alert=async id=>(await state()).alerts.find(a=>a.id===id);
 const saved=async(id,price)=>until(async()=>{const a=await alert(id);return a?.price===price?a:false;});
 const source=price=>post('/source',{symbol:'SOLUSDT',price});
 const start=async(target,email,password)=>{await target.goto(base+'/Account/Login?ReturnUrl=%2Fuygulama%2Falarmlar');await target.locator('[name="Input.Email"]').fill(email);await target.locator('[name="Input.Password"]').fill(password);await target.getByRole('button',{name:'Giriş yap',exact:true}).click();await target.waitForURL('**/uygulama/alarmlar');await target.getByTestId('alert-list').waitFor();};
 const edit=async id=>{await row(id).getByRole('button',{name:'SOLUSDT alarmını düzenle',exact:true}).click();await p.getByRole('heading',{name:'Alarmı düzenle',exact:true}).waitFor();};
 const chartItems=id=>chart.locator(`[data-palert-id="${id}"]`);
 const chartsCount=async count=>chart.waitForFunction(count=>[...document.querySelectorAll('.market-persistent-alerts')].length===2&&[...document.querySelectorAll('.market-persistent-alerts')].every(e=>Number(e.dataset.count)===count&&Number(e.dataset.lines)===count),count);
 try{
  await p.goto(base+'/Account/Login');const password=await p.evaluate(()=>crypto.randomUUID()+crypto.randomUUID()+'Aa1!');
  const a=await post('/provision',{tag:'A',password});await post('/stream/auto',{enabled:true});await post('/mutate',{action:'clear'});await source(150);await post('/poll');
  await start(p,a.email,password);await field().fill('151');await telegram().check();await form().getByRole('button',{name:'Alarm oluştur',exact:true}).click();
  const first=await until(async()=>{const s=await state();return s.alerts.length===1?s.alerts[0]:false;}),id=first.id;
  await row(id).waitFor();await edit(id);
  check('edit-prefills-price-direction-channel-and-focus',await field().inputValue()==='151'&&await direction().inputValue()==='Above'&&await telegram().isChecked()&&await field().evaluate(e=>e===document.activeElement));
  check('symbol-cannot-change-during-edit',await form().getByLabel('Coin çifti').isDisabled());
  await field().fill('152,501');await form().getByRole('button',{name:'Değişiklikleri kaydet',exact:true}).click();await until(async()=>(await p.locator('.alert-feedback').innerText()).includes('fiyat adımına'));
  check('invalid-tick-shows-inline-feedback-and-preserves-draft',await field().inputValue()==='152,501'&&(await alert(id)).price===151);
  await field().fill('152,5');await direction().selectOption('Below');await telegram().uncheck();
  await until(async()=>(await p.locator('.alert-sources').innerText()).includes('İzleniyor'));await p.waitForTimeout(3300);
  check('automatic-refresh-keeps-unsaved-draft',await field().inputValue()==='152,5'&&await direction().inputValue()==='Below'&&!(await telegram().isChecked()));
  await field().press('Enter');const changed=await saved(id,152.5);await p.getByRole('heading',{name:'Yeni alarm',exact:true}).waitFor();
  check('keyboard-submit-updates-same-record',changed.direction===1&&!changed.telegramRequested&&changed.createdAt===first.createdAt&&(await state()).alerts.length===1);
  check('updated-time-is-visible',(await row(id).innerText()).includes('Düzenlendi:'));
  await edit(id);await field().fill('888');await form().getByRole('button',{name:'Vazgeç',exact:true}).click();check('cancel-edit-does-not-write',(await alert(id)).price===152.5&&await field().inputValue()==='');
  await edit(id);await field().fill('153');const before=await alert(id);await post('/act',{action:'update',id,revision:before.updatedAt,price:154,direction:0,telegram:false});
  await until(async()=>(await p.locator('.alert-edit-note').innerText()).includes('Bu alarm değişti'));
  check('other-tab-update-disables-stale-submit-with-draft-intact',await field().inputValue()==='153'&&await form().getByRole('button',{name:'Değişiklikleri kaydet',exact:true}).isDisabled());
  await form().getByRole('button',{name:'Vazgeç',exact:true}).click();await edit(id);await field().fill('150,2');await form().getByRole('button',{name:'Değişiklikleri kaydet',exact:true}).click();await saved(id,150.2);
  chart=await ctx.newPage();chart.on('pageerror',e=>errors.push(e.message));await chart.goto(base+'/uygulama/akis');
  await chart.getByRole('button',{name:'Canlı kaydı başlat',exact:true}).click();await chart.waitForFunction(()=>Number(document.querySelector('.market-chart-client')?.dataset.sourceCandles)>=50&&document.querySelector('.market-chart-client')?.dataset.chartReady==='true');
  await chart.getByRole('button',{name:'İkinci grafiği aç',exact:true}).click();await chartsCount(1);
  check('active-level-and-one-line-reach-both-charts',await chartItems(id).count()===2&&await chartItems(id).evaluateAll(es=>es.every(e=>e.innerText.includes('150,2')&&e.innerText.includes('Yukarı'))));
  await edit(id);await field().fill('150,1');await direction().selectOption('Below');await telegram().check();await form().getByRole('button',{name:'Değişiklikleri kaydet',exact:true}).click();await saved(id,150.1);
  await until(async()=>await chartItems(id).evaluateAll(es=>es.length===2&&es.every(e=>e.innerText.includes('150,1')&&e.innerText.includes('Aşağı')&&e.innerText.includes('Telegram'))));await chartsCount(1);
  check('editing-refreshes-both-chart-lines-without-duplicates',true);
  await chart.locator('[data-chart-pair]').screenshot({path:out+'/two-charts-edited-level.png'});
  await source(151);await until(async()=>(await state()).sources.some(x=>x.symbol==='SOLUSDT'&&x.price===151));await source(150);
  await until(async()=>(await alert(id)).state===1);await row(id).getByRole('button',{name:'SOLUSDT alarmını yeniden kur',exact:true}).waitFor();await chartsCount(0);
  await until(async()=>{const s=await state();return s.alerts.find(x=>x.id===id)?.telegramDeliveryId&&s.deliveries.some(x=>x.state===2);});const proof=await alert(id);
  await row(id).getByRole('button',{name:'SOLUSDT alarmını yeniden kur',exact:true}).click();const child=await until(async()=>(await state()).alerts.find(x=>x.rearmedFromId===id));await row(child.id).waitFor();
  check('single-click-rearm-creates-new-linked-active-record',child.id!==id&&child.state===0&&child.price===150.1&&child.direction===1&&child.telegramRequested);
  check('UI-rearm-preserves-trigger-and-delivery-proof',JSON.stringify(await alert(id))===JSON.stringify(proof));
  check('old-row-explains-rearm-and-hides-repeat-button',(await row(id).innerText()).includes('Bu uyarıdan yeni bir alarm kuruldu.')&&await row(id).getByRole('button',{name:'SOLUSDT alarmını yeniden kur',exact:true}).count()===0);
  check('new-row-explains-history-link',(await row(child.id).innerText()).includes('Önceki uyarıdan yeniden kuruldu.'));
  await chartsCount(1);check('rearmed-level-replaces-triggered-level-on-both-charts',await chartItems(child.id).count()===2&&await chartItems(id).count()===0);
  await p.screenshot({path:out+'/alarm-management-desktop.png',fullPage:true});
  for(const width of [390,768,1440]){
   await p.setViewportSize({width,height:width===390?844:1100});await edit(child.id);await field().fill('150,15');await field().focus();await p.keyboard.press('Tab');
   check('keyboard-price-to-direction-'+width,await direction().evaluate(e=>e===document.activeElement));
   check('no-horizontal-overflow-'+width,await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1));
   check('44px-action-targets-'+width,await p.locator('.alerts-page button').evaluateAll(es=>es.filter(e=>e.getClientRects().length&&!e.disabled).every(e=>{const r=e.getBoundingClientRect();return r.height>=43.5&&r.width>=43.5;})));
   await p.locator('.alert-create').screenshot({path:out+'/alarm-edit-'+width+'.png'});await form().getByRole('button',{name:'Vazgeç',exact:true}).click();
  }
  await p.emulateMedia({forcedColors:'active'});await edit(child.id);await p.locator('.alert-create').screenshot({path:out+'/alarm-edit-forced-colors.png'});check('forced-colors-retains-readable-controls',await form().getByRole('button',{name:'Değişiklikleri kaydet',exact:true}).isVisible());await form().getByRole('button',{name:'Vazgeç',exact:true}).click();await p.emulateMedia({forcedColors:'none'});
  await edit(child.id);await field().fill('999');await source(151);await until(async()=>(await state()).sources.some(x=>x.symbol==='SOLUSDT'&&x.price===151));await source(150);await until(async()=>(await alert(child.id)).state===1);
  await until(async()=>(await p.locator('.alert-edit-note').innerText()).includes('Bu alarm değişti'));
  check('trigger-during-edit-keeps-draft-and-prevents-overwrite',await field().inputValue()==='999'&&await form().getByRole('button',{name:'Değişiklikleri kaydet',exact:true}).isDisabled());await form().getByRole('button',{name:'Vazgeç',exact:true}).click();
  await post('/mutate',{action:'role',value:'viewer'});await until(async()=>await form().getByRole('button',{name:'Alarm oluştur',exact:true}).isDisabled());
  check('role-change-removes-edit-and-rearm-actions',await p.getByRole('button',{name:'SOLUSDT alarmını yeniden kur',exact:true}).count()===0&&await p.getByRole('button',{name:'SOLUSDT alarmını düzenle',exact:true}).count()===0);await post('/mutate',{action:'role',value:'owner'});
  await until(async()=>await row(child.id).getByRole('button',{name:'SOLUSDT alarmını yeniden kur',exact:true}).isVisible());
  await chart.close();chart=null;await p.close();await post('/restart');p=await ctx.newPage();p.on('pageerror',e=>errors.push(e.message));await p.goto(base+'/uygulama/alarmlar');await row(child.id).waitFor();
  check('restart-preserves-visible-triggered-history',(await row(child.id).getAttribute('data-state'))==='Triggered'&&(await row(id).innerText()).includes('Bu uyarıdan yeni bir alarm kuruldu.'));
  check('no-browser-runtime-errors',errors.length===0,errors);
 }catch(e){failure={message:e.message,stack:e.stack};await p.screenshot({path:out+'/ui-failure.png',fullPage:true}).catch(()=>{});}
 finally{await ctx.close();}
 return {passed:!failure,total:checks.length,checks,failure,errors,scope:'Real Identity browser flow, SQL, two production charts, responsive and keyboard, native WebSocket and loopback Telegram'};
}
