async page => {
 const out='C:/Users/User/.codex/visualizations/2026/10/28/01a183d4-f13b-7b70-9f1e-a7df940967fc/flow-start-20261029',base='http://127.0.0.1:5224',api='http://127.0.0.1:5225';
 const ctx=await page.context().browser().newContext({viewport:{width:1440,height:1100}}),p=await ctx.newPage(),checks=[],errors=[];let failure;
 p.on('pageerror',e=>errors.push(e.message));
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
 const post=async(path,data={})=>{const r=await ctx.request.post(api+path,{data});if(!r.ok())throw new Error(path+':'+r.status());const t=await r.text();return t?JSON.parse(t):null;};
 const source=async()=>(await(await ctx.request.get(api+'/flow/state')).json()).source;
 const allState=async()=>(await(await ctx.request.get(api+'/flow/state')).json());
 const until=async fn=>{const end=Date.now()+26000;while(Date.now()<end){const r=await fn();if(r)return r;await new Promise(r=>setTimeout(r,80));}throw new Error('Condition timeout');};
 const start=()=>p.locator('[data-testid=flow-start]'),state=()=>p.locator('[data-testid=flow-status]').getAttribute('data-state');
 const open=async()=>{await p.goto(base+'/uygulama/akis');await p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true');};
 const setup=(mode,blockStorage=false)=>post('/flow/setup',{mode,blockStorage});
 const live=()=>p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='live'&&Number(document.querySelector('.market-chart-client')?.dataset.sourceCandles)>3,null,{timeout:26000});
 const fail=code=>p.waitForFunction(code=>document.querySelector('.flow-error')?.dataset.errorCode===code&&!document.querySelector('[data-testid=flow-start]')?.disabled,code,{timeout:26000});
 const stop=async()=>{await p.getByRole('button',{name:'Durdur ve incele',exact:true}).click();await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='stopped');};
 try {
  await until(async()=>{try{return(await ctx.request.get(base+'/health/ready',{timeout:1000})).ok();}catch{return false;}});
  await p.goto(base+'/Account/Login');const password=await p.evaluate(()=>crypto.randomUUID()+crypto.randomUUID()+'aA1!');const a=await post('/provision',{tag:'A',password});await post('/provision',{tag:'B',password});
  await p.locator('[name="Input.Email"]').fill(a.email);await p.locator('[name="Input.Password"]').fill(password);await p.getByRole('button',{name:'Giriş yap',exact:true}).click();await p.waitForURL(u=>!u.pathname.includes('/Login'));
  await setup('once-503');await open();const initial=(await source()).files.length;const at=Date.now();await start().dblclick();await live();let s=await source();
  check('cold-first-503-recovers-with-one-user-action',s.calls===2&&s.requests[0].status===503&&s.requests[1].status===200,s.requests);
  check('double-click-creates-only-one-durable-record',s.files.length===initial+1,s.files);
  check('source-recovery-is-bounded',Date.now()-at<20000);await stop();
  const record=await p.getByLabel('Kayıtlı oturum',{exact:true}).locator('option').nth(1).getAttribute('value');await p.getByLabel('Kayıtlı oturum',{exact:true}).selectOption(record);await p.getByRole('button',{name:'Oturumu aç',exact:true}).click();await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='recorded');
  const count=await p.locator('.market-chart-client').first().getAttribute('data-source-candles');
  for(const [mode,code,calls]of[['always-503','source_unavailable',3],['malformed','metadata_invalid',1],['wrong-symbol','metadata_invalid',1],['forbidden','source_rejected',1],['redirect','source_rejected',1],['oversize','metadata_invalid',1]]){
   await setup(mode);const before=(await source()).files.length;await start().click();await fail(code);s=await source();
   check(mode+'-correct-safe-error-and-attempt-count',s.calls===calls&&!((await p.locator('.flow-error').innerText()).includes('PRIVATE_PROVIDER_DETAIL')),{calls:s.calls,error:await p.locator('.flow-error').innerText()});
   check(mode+'-preserves-reviewed-record-and-files',await state()==='recorded'&&await p.locator('.market-chart-client').first().getAttribute('data-source-candles')===count&&s.files.length===before);
  }
  await setup('rate-limit');await start().click();await fail('source_rate_limited');check('429-does-not-inline-retry', (await source()).calls===1);
  const rateAt=Date.now();await start().click();await fail('source_rate_limited');check('Retry-After-prevents-immediate-repeat-provider-call',(await source()).calls===1&&Date.now()-rateAt<3000);
  await setup('once-timeout');await open();const timeoutFiles=(await source()).files.length;await start().click();await live();s=await source();
  check('cold-timeout-recovers-and-aborts-first-HTTP-request',s.calls===2&&s.requests.some(x=>x.cancelled));check('timeout-recovery-opens-only-one-file',s.files.length===timeoutFiles+1);await stop();
  await setup('always-timeout');await open();const timeoutAt=Date.now(),failedFiles=(await source()).files.length;await start().click();await fail('source_timeout');s=await source();
  check('persistent-timeout-respects-total-20-second-budget',Date.now()-timeoutAt<24000&&s.calls<=3,{elapsedMs:Date.now()-timeoutAt,calls:s.calls});check('failed-timeout-has-no-record-or-false-live-state',s.files.length===failedFiles&&await state()==='idle');
  for(const width of [390,1440]){await p.setViewportSize({width,height:width===390?844:1100});check('error-readable-without-horizontal-overflow-'+width,await p.locator('.flow-error').isVisible()&&await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1));await p.screenshot({path:out+'/flow-start-error-'+width+'.png'});}
  await setup('slow');await open();await start().click();await p.locator('[data-testid=flow-starting]').waitFor();check('pending-start-is-visible-and-disables-duplicate-start',await start().isDisabled()&&(await start().innerText()).includes('Başlatılıyor'));
  await p.screenshot({path:out+'/flow-start-pending.png'});const cancelledFiles=(await source()).files.length;await p.locator('a[href="/uygulama/alarmlar"]').first().click();await p.waitForURL(u=>u.pathname==='/uygulama/alarmlar');await until(async()=>(await source()).requests.some(x=>x.cancelled));
  await new Promise(r=>setTimeout(r,3200));check('navigation-cancels-preparation-without-ghost-record',(await source()).files.length===cancelledFiles);
  await setup('ok',true);await open();await start().click();await fail('recording_storage');s=await source();check('storage-failure-is-specific-and-never-retried',s.calls===1&&(await p.locator('.flow-error').innerText()).includes('kayıt'));
  await setup('ok');await open();const okFiles=(await source()).files.length;await start().click();await live();s=await source();check('ordinary-cold-start-stays-one-request-and-one-file',s.calls===1&&s.files.length===okFiles+1);await stop();
  const diagnostic=await allState();check('safe-stage-diagnostics-exist',diagnostic.logs.some(x=>x.message.includes('metadata'))&&diagnostic.logs.some(x=>x.message.includes('recording_storage')));
  check('provider-body-and-private-exception-details-not-exposed',!JSON.stringify(diagnostic.logs).includes('PRIVATE_PROVIDER_DETAIL'));
  const lifecycle=await(await ctx.request.get(api+'/diagnostics')).json();check('no-browser-or-disposal-errors',errors.length===0&&lifecycle.disposalErrors.length===0,{errors,disposal:lifecycle.disposalErrors});
 }catch(e){failure={message:e.message,stack:e.stack};await p.screenshot({path:out+'/flow-start-failure.png',fullPage:true}).catch(()=>{});}
 finally{await ctx.close();}
 return {passed:!failure,checks,errors,failure,boundary:'Actual production Web/Identity/SQL and flow service, real loopback HTTP fault server and file journal. No real user, external Telegram message or trading action.'};
}
