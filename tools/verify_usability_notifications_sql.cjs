async page => {
 const out='C:/Users/User/.codex/visualizations/2026/10/29/01a187a9-2e68-7712-b49a-0153f4894a56/usability-refinement',base='http://127.0.0.1:5220',api='http://127.0.0.1:5221';
 const checks=[],errors=[],ctx=await page.context().browser().newContext({locale:'tr-TR',timezoneId:'Europe/Istanbul',viewport:{width:1440,height:1000}}),p=await ctx.newPage();let viewer,failure;
 p.on('pageerror',e=>errors.push(e.message));
 const check=(name,passed,detail)=>{checks.push({name,passed:!!passed,detail});if(!passed)throw new Error(name+': '+JSON.stringify(detail));};
 const post=async(path,data)=>{const r=await ctx.request.post(api+path,{data});if(!r.ok())throw new Error(path+' '+r.status());return r;};
 const password=()=>p.evaluate(()=> 'Aa!7'+Array.from(crypto.getRandomValues(new Uint8Array(30)),x=>x.toString(16).padStart(2,'0')).join(''));
 const login=async(q,email,secret)=>{await q.goto(base+'/Account/Login');await q.getByLabel('E-posta adresi',{exact:true}).fill(email);await q.getByLabel('Şifre',{exact:true}).fill(secret);await q.getByRole('button',{name:'Giriş yap',exact:true}).click();await q.waitForURL('**/uygulama');};
 const saved=()=>p.locator('.delivery-card .notification-feedback[data-success="true"]').waitFor();
 const save=()=>p.getByRole('button',{name:'Zaman ayarlarını kaydet',exact:true}).click();
 try{
  const a=await password(),b=await password();await post('/provision',{tag:'A',password:a});await post('/provision',{tag:'B',password:b});await post('/beginner/viewer');
  await login(p,'acceptance-a@example.invalid',a);await p.goto(base+'/uygulama/bildirimler');await p.getByRole('button',{name:'Fiyat alarmı',exact:true}).waitFor();
  const toggle=p.getByRole('button',{name:'Fiyat alarmı',exact:true});await toggle.click();await p.locator('.notification-events .notification-feedback[data-success="true"]').waitFor();check('preference-saved-immediately',await toggle.getAttribute('aria-pressed')==='false');
  await p.reload();await toggle.waitFor();check('preference-persists-in-sql',await toggle.getAttribute('aria-pressed')==='false'&&(await toggle.innerText()).includes('Kapalı'));
  await p.getByLabel('Gönderim biçimi',{exact:true}).selectOption('Digest');await p.getByLabel('Saat dilimi',{exact:true}).selectOption('UTC');await p.getByLabel('Sessiz saat başlangıcı',{exact:true}).fill('22:15');await p.getByLabel('Sessiz saat bitişi',{exact:true}).fill('07:30');
  check('unsaved-schedule-visible',await p.locator('.schedule-unsaved').isVisible());await save();await saved();check('schedule-saves-without-changing-event',await toggle.getAttribute('aria-pressed')==='false');
  check('saved-feedback-local-and-dirty-cleared',await p.locator('.schedule-unsaved').count()===0&&await p.locator('.delivery-card .notification-feedback').count()===1);
  await p.reload();await toggle.waitFor();check('overnight-schedule-persists',await p.getByLabel('Sessiz saat başlangıcı',{exact:true}).inputValue()==='22:15'&&await p.getByLabel('Sessiz saat bitişi',{exact:true}).inputValue()==='07:30');
  check('timezone-and-delivery-persist',await p.getByLabel('Saat dilimi',{exact:true}).inputValue()==='UTC'&&await p.getByLabel('Gönderim biçimi',{exact:true}).inputValue()==='Digest');
  await p.getByLabel('Sessiz saat bitişi',{exact:true}).fill('');await save();await p.locator('.delivery-card .notification-feedback[data-success="false"]').waitFor();check('incomplete-hours-not-saved',true);
  await p.reload();await toggle.waitFor();check('invalid-save-keeps-previous-pair',await p.getByLabel('Sessiz saat bitişi',{exact:true}).inputValue()==='07:30');
  await p.getByLabel('Saat dilimi',{exact:true}).selectOption('Europe/Istanbul');await toggle.click();await p.locator('.notification-events .notification-feedback[data-success="true"]').waitFor();check('toggle-does-not-clear-unsaved-schedule',await p.locator('.schedule-unsaved').isVisible());
  await p.reload();await toggle.waitFor();check('event-and-schedule-save-independent',await toggle.getAttribute('aria-pressed')==='true'&&await p.getByLabel('Saat dilimi',{exact:true}).inputValue()==='UTC');
  await p.getByRole('button',{name:'Sessiz saatleri kaldır',exact:true}).click();await save();await saved();await p.reload();await toggle.waitFor();check('quiet-hours-removal-persists',await p.getByLabel('Sessiz saat başlangıcı',{exact:true}).inputValue()===''&&await p.getByLabel('Sessiz saat bitişi',{exact:true}).inputValue()==='');
  await p.getByLabel('Saat dilimi',{exact:true}).selectOption('Europe/Istanbul');await save();await saved();await p.reload();await toggle.waitFor();check('istanbul-selection-persists',await p.getByLabel('Saat dilimi',{exact:true}).inputValue()==='Europe/Istanbul');
  await p.setViewportSize({width:375,height:812});await toggle.click();await p.locator('.notification-events .notification-feedback[data-success="true"]').waitFor();check('mobile-success-next-to-preference',await p.locator('.notification-events .notification-feedback').isVisible());await p.screenshot({path:out+'/notification-sql-success-mobile.png',fullPage:true});
  viewer=await page.context().browser().newContext({locale:'tr-TR',timezoneId:'Europe/Istanbul',viewport:{width:375,height:812}});const v=await viewer.newPage();await login(v,'acceptance-b@example.invalid',b);await v.goto(base+'/uygulama/bildirimler');await v.getByText('Yalnız görüntüleme',{exact:true}).waitFor();
  check('viewer-sees-saved-workspace-preferences',await v.getByRole('button',{name:'Fiyat alarmı',exact:true}).getAttribute('aria-pressed')==='false');
  check('viewer-cannot-edit',await v.locator('.notification-toggle:enabled').count()===0&&await v.locator('.delivery-card input:enabled,.delivery-card select:enabled,.delivery-card button:enabled').count()===0);
  const state=await(await ctx.request.get(api+'/beginner/state')).json();check('no-strategies-orders-or-deployments-created',state.orders===0&&state.deployments===0&&state.versions.length===0);
  check('no-browser-errors',errors.length===0,errors);
 }catch(e){failure=String(e);await p.screenshot({path:out+'/sql-failure.png',fullPage:true}).catch(()=>{});}
 finally{await viewer?.close();await ctx.close();}
 return {passed:!failure,checks,errors,failure};
}
