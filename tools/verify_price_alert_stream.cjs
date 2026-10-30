async page => {
 const base='http://127.0.0.1:5224',api='http://127.0.0.1:5225',out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/alarm-management-20261028';
 const ctx=await page.context().browser().newContext({viewport:{width:1440,height:1100},timezoneId:'Europe/Istanbul'});
 let p=await ctx.newPage(),failure;const checks=[],errors=[];p.on('pageerror',e=>errors.push(e.message));
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
 const get=async path=>{const r=await ctx.request.get(api+path);if(!r.ok())throw new Error(path+':'+r.status());return r.json();};
 const post=async(path,data={})=>{const r=await ctx.request.post(api+path,{data});if(!r.ok())throw new Error(path+':'+r.status()+':'+await r.text());const t=await r.text();return t?JSON.parse(t):null;};
 const until=async(fn,timeout=15000)=>{const end=Date.now()+timeout;while(Date.now()<end){const result=await fn();if(result)return result;await new Promise(r=>setTimeout(r,60));}throw new Error('Condition timeout');};
 const state=()=>get('/state'),stream=()=>get('/stream/state');
 const alert=async id=>(await state()).alerts.find(x=>x.id===id);
 const create=async(price=101,direction=0,telegram=false,extra={})=>(await post('/act',{action:'create',symbol:'SOLUSDT',price,direction,telegram,...extra})).id;
 const peers=async(symbol,count=1)=>until(async()=>{const list=(await stream()).peers.filter(x=>x.symbol===symbol);return list.length===count?list:false;});
 const frame=async(symbol,price,mode='valid',extra={})=>post('/stream/frame',{symbol,price,mode,...extra});
 const seen=async(symbol,row)=>until(async()=>{const s=(await state()).sources.find(x=>x.symbol===symbol);return s&&s.price===Number(row.p)&&new Date(s.sourceTime).getTime()===row.T?s:false;});
 const baseline=async(symbol='SOLUSDT',price=100)=>{await post('/poll');await peers(symbol);let row=await frame(symbol,price);await seen(symbol,row);row=await frame(symbol,price);await seen(symbol,row);return row;};
 const empty=async()=>{await post('/mutate',{action:'cancel-all'});await post('/poll');await until(async()=>(await stream()).peers.length===0);};
 const crossed=async id=>until(async()=>{const a=await alert(id);return a?.state===1?a:false;});
 try{
  await p.goto(base+'/Account/Login');const password=await p.evaluate(()=>crypto.randomUUID()+crypto.randomUUID()+'Aa1!');
  const a=await post('/provision',{tag:'A',password});await post('/provision',{tag:'B',password});await empty();await post('/mutate',{action:'clear'});
  await post('/source',{symbol:'SOLUSDT',price:100});await post('/stream/auto',{enabled:true});
  check('no-active-alert-no-WebSocket', (await stream()).peers.length===0);
  await p.goto(base+'/Account/Login?ReturnUrl=%2Fuygulama%2Falarmlar');await p.locator('[name="Input.Email"]').fill(a.email);await p.locator('[name="Input.Password"]').fill(password);await p.getByRole('button',{name:'Giriş yap',exact:true}).click();await p.waitForURL('**/uygulama/alarmlar');
  await p.locator('.alert-create input[inputmode=decimal]').fill('101');await p.locator('.alert-create input[type=checkbox]').check();await p.getByRole('button',{name:'Alarm oluştur',exact:true}).click();
  await until(async()=>(await state()).alerts.length===1);const first=(await state()).alerts[0].id;await peers('SOLUSDT');await until(async()=>(await state()).sources.some(x=>x.symbol==='SOLUSDT'&&x.healthy&&x.price===100));
  check('UI-creates-real-SQL-alert-and-shows-stream-copy',(await p.locator('.alert-explanation').innerText()).includes('canlı fiyat akışında'));
  await until(async()=>(await p.locator('.alert-sources').innerText()).includes('Anlık fiyat akışı'));
  await p.screenshot({path:out+'/stream-alarm-desktop.png'});await p.setViewportSize({width:390,height:844});await p.locator('.alert-explanation').scrollIntoViewIfNeeded();await p.screenshot({path:out+'/stream-alarm-mobile.png'});
  check('mobile-stream-explanation-contained',await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1));
  await p.close();await post('/stream/auto',{enabled:false});await baseline();
  const start=Date.now(),burst=await post('/stream/burst',{symbol:'SOLUSDT',prices:[100,102,100]});const elapsed=Date.now()-start;const fired=await crossed(first);
  check('subsecond-returning-burst-triggers-at-middle-packet',elapsed<1000&&fired.observedPrice===102&&fired.sourceTradeId===burst[1].a&&new Date(fired.sourceTime).getTime()===burst[1].T,{elapsedMs:elapsed,middleId:burst[1].a});
  const delivered=await until(async()=>{const s=await state();return s.deliveries.some(x=>x.state===2)?s:false;});
  check('page-closed-background-worker-delivers-once',delivered.messages.length===1&&delivered.deliveries.length===1&&delivered.deliveries[0].attemptCount===1);
  const below=await create(99,1);await baseline();const down=await post('/stream/burst',{symbol:'SOLUSDT',prices:[100,98,100]});const downResult=await crossed(below);
  check('downward-returning-burst-is-not-missed',downResult.observedPrice===98&&downResult.sourceTradeId===down[1].a);
  await empty();
  const initial=await create();await post('/poll');await peers('SOLUSDT');let initialRow=await frame('SOLUSDT',102);await seen('SOLUSDT',initialRow);check('first-price-beyond-threshold-is-only-baseline',(await alert(initial)).state===0);await frame('SOLUSDT',100);await frame('SOLUSDT',102);await crossed(initial);
  await empty();const late=await create();await post('/poll');await peers('SOLUSDT');let oldRow=await frame('SOLUSDT',100,'valid',{offsetMs:-1000});await seen('SOLUSDT',oldRow);let freshRow=await frame('SOLUSDT',102);await seen('SOLUSDT',freshRow);
  check('packet-before-alarm-creation-cannot-arm-it',(await alert(late)).state===0);await empty();
  const duplicate=await create();const original=await baseline();await frame('SOLUSDT',100,'duplicate');
  check('exact-duplicate-does-not-trigger',(await alert(duplicate)).state===0);let fragmented=await frame('SOLUSDT',100,'fragmented');await seen('SOLUSDT',fragmented);await frame('SOLUSDT',102,'fragmented');await crossed(duplicate);check('fragmented-valid-text-is-reassembled',true);await empty();
  const gap=await create();await baseline();const skipped=await frame('SOLUSDT',102,'gap');const gapSource=await seen('SOLUSDT',skipped);
  check('missing-ID-resets-baseline-with-visible-status',(await alert(gap)).state===0&&!gapSource.healthy&&gapSource.message.includes('Paket boşluğu'));await frame('SOLUSDT',100);await frame('SOLUSDT',102);await crossed(gap);await empty();
  for(const mode of ['changed-duplicate','regressed','regressed-time','wrong-symbol','wrong-event','cm','bad-price','old','future','invalid','huge','binary']){
   const id=await create();await baseline();const prior=(await peers('SOLUSDT'))[0].id;await frame('SOLUSDT',102,mode);
   await until(async()=>{const list=(await stream()).peers.filter(x=>x.symbol==='SOLUSDT');return list.length===1&&list[0].id!==prior;});
   const restart=await frame('SOLUSDT',102);await seen('SOLUSDT',restart);check(mode+'-reconnects-without-inferred-crossing',(await alert(id)).state===0);
   await frame('SOLUSDT',100);await frame('SOLUSDT',102);await crossed(id);await empty();
  }
  for(const reason of ['network-close','idle-timeout']){
   const id=await create();await baseline();const prior=(await peers('SOLUSDT'))[0].id;if(reason==='network-close')await post('/stream/disconnect',{symbol:'SOLUSDT'});
   await until(async()=>{const list=(await stream()).peers.filter(x=>x.symbol==='SOLUSDT');return list.length===1&&list[0].id!==prior;});
   const restart=await frame('SOLUSDT',102);await seen('SOLUSDT',restart);check(reason+'-automatic-reconnect-safe-baseline',(await alert(id)).state===0);await empty();
  }
  await post('/stream/auto',{enabled:true});await create(101);await create(103,0,false,{tag:'B',workspace:'shared'});await create(60001,0,false,{symbol:'BTCUSDT'});await create(3001,0,false,{symbol:'ETHUSDT'});
  await until(async()=>(await stream()).peers.length===3);
  check('one-shared-socket-per-active-symbol-across-users',(await stream()).peers.every((x,_,all)=>all.filter(y=>y.symbol===x.symbol).length===1));
  const foreign=await post('/act',{action:'chart',tag:'B',workspace:'shared',symbol:'SOLUSDT'});check('new-stream-preserves-private-chart-levels',foreign.activeAlerts.length===1&&foreign.activeAlerts[0].price===103);
  await empty();await post('/stream/auto',{enabled:false});
  const revoked=await create();await baseline();await post('/mutate',{action:'membership'});await frame('SOLUSDT',102);await new Promise(r=>setTimeout(r,100));check('membership-revocation-blocks-cached-alert-in-SQL',(await alert(revoked)).state===0);await post('/mutate',{action:'membership'});await empty();
  const inactive=await create();await baseline();await post('/mutate',{action:'inactive-workspace'});await frame('SOLUSDT',102);await new Promise(r=>setTimeout(r,100));check('inactive-workspace-blocks-cached-alert-in-SQL',(await alert(inactive)).state===0);await post('/mutate',{action:'inactive-workspace'});await empty();
  const cancelled=await create();await baseline();await post('/act',{action:'cancel',id:cancelled});await frame('SOLUSDT',102);await post('/poll');check('cancel-before-cache-refresh-stays-cancelled',(await alert(cancelled)).state===2);await empty();
  const workload=await create(1000);await baseline();const before=(await get('/diagnostics')).dbCommands;
  const batch=await post('/stream/burst',{symbol:'SOLUSDT',prices:Array.from({length:100},(_,i)=>100+i/100)});await seen('SOLUSDT',batch.at(-1));const after=(await get('/diagnostics')).dbCommands;
  check('100-noncrossing-packets-do-not-query-SQL-per-tick',after-before<25,{packets:100,dbCommands:after-before});await empty();
  await post('/mutate',{action:'clear'});const race=await create(101,0,true);await post('/race-init');await post('/poll');await peers('SOLUSDT',2);let row=await frame('SOLUSDT',100);await seen('SOLUSDT',row);row=await frame('SOLUSDT',100);await seen('SOLUSDT',row);await frame('SOLUSDT',102);await crossed(race);
  await until(async()=>(await state()).alerts[0].telegramQueueCompletedAt);await post('/deliver');const racing=await state();
  check('two-real-workers-trigger-and-queue-once',racing.alerts.length===1&&racing.deliveries.length===1&&racing.messages.length===1);
  await empty();await post('/restart');await post('/stream/auto',{enabled:false});const persisted=await create();await baseline();await post('/restart');await post('/poll');await peers('SOLUSDT');const restartPrice=await frame('SOLUSDT',102);await seen('SOLUSDT',restartPrice);
  check('server-restart-retains-alarm-and-resets-baseline',(await alert(persisted)).state===0);await frame('SOLUSDT',100);await frame('SOLUSDT',102);await crossed(persisted);
  check('fresh-crossing-after-server-restart-still-triggers',true);await empty();
  const final=await state(),diag=await get('/diagnostics');
  check('REST-latest-price-polling-is-removed',final.marketRequests.length===0);
  check('stable-outbox-event-keys-remain-unique',new Set(final.deliveries.map(x=>x.eventKey)).size===final.deliveries.length);
  check('no-browser-or-disposed-service-errors',errors.length===0&&diag.disposalErrors.length===0,{errors,disposalErrors:diag.disposalErrors});
 }catch(error){failure=error.stack||error.message;if(!p.isClosed())await p.screenshot({path:out+'/stream-failure.png',fullPage:true}).catch(()=>{});}
 finally{await ctx.close();}
 return{passed:!failure,checks,errors,failure,boundary:'Production SQL/Identity/monitor/stream/Telegram workers driven through real loopback WebSocket frames and HTTP targets. Normal Playwright; no real Telegram or order.'};
}
