async page => {
 const ctx=await page.context().browser().newContext(),api='http://127.0.0.1:5225',checks=[];let failure;const races=[];
 const get=async p=>(await ctx.request.get(api+p)).json();
 const response=async(path,data={})=>{const r=await ctx.request.post(api+path,{data});const t=await r.text();return {status:r.status(),body:t?JSON.parse(t):null};};
 const post=async(p,d={})=>{const r=await response(p,d);if(r.status!==200)throw new Error(p+':'+JSON.stringify(r));return r.body;};
 const until=async fn=>{const end=Date.now()+15000;while(Date.now()<end){const v=await fn();if(v)return v;await new Promise(r=>setTimeout(r,50));}throw new Error('Condition timeout');};
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
 const state=()=>get('/state'),alert=async id=>(await state()).alerts.find(x=>x.id===id);
 const frame=(price,offsetMs=0)=>post('/stream/frame',{symbol:'SOLUSDT',mode:'valid',price,offsetMs});
 const seen=async row=>until(async()=>(await state()).sources.some(x=>x.symbol==='SOLUSDT'&&x.price===Number(row.p)&&new Date(x.sourceTime).getTime()===row.T));
 const clear=async()=>{await post('/mutate',{action:'cancel-all'});await post('/poll');await until(async()=>(await get('/stream/state')).peers.length===0);await post('/mutate',{action:'clear'});};
 try{
  await post('/stream/auto',{enabled:false});await clear();
  for(let i=0;i<10;i++){
   const id=(await post('/act',{action:'create',price:101,telegram:true})).id;
   const original=await alert(id);await post('/poll');await until(async()=>(await get('/stream/state')).peers.some(x=>x.symbol==='SOLUSDT'));await seen(await frame(100));
   const [edit,cross]=await Promise.all([response('/act',{action:'update',id,revision:original.createdAt,price:103,telegram:false}),frame(102)]);
   await seen(cross);const row=await alert(id);races.push({iteration:i,editStatus:edit.status,state:row.state,price:row.price,observedPrice:row.observedPrice});
   check('simultaneous-edit-and-crossing-'+i,edit.status===200?row.price===103&&row.state===0&&row.triggeredAt===null:edit.status===400&&row.price===101&&row.state===1&&row.observedPrice===102,races.at(-1));
   await clear();
  }
  for(let i=0;i<3;i++){
   const id=(await post('/act',{action:'create',price:101})).id,a=await alert(id);
   const [edit,cancel]=await Promise.all([response('/act',{action:'update',id,revision:a.createdAt,price:103}),response('/act',{action:'cancel',id})]);
   const row=await alert(id);check('simultaneous-edit-and-cancel-'+i,cancel.status===200&&row.state===2&&(edit.status===200?row.price===103:edit.status===400&&row.price===101));await clear();
  }
  const late=(await post('/act',{action:'create',price:101})).id;await post('/poll');await until(async()=>(await get('/stream/state')).peers.length===1);
  const old=await frame(100);await seen(old);await new Promise(r=>setTimeout(r,180));const original=await alert(late);
  await post('/act',{action:'update',id:late,revision:original.createdAt,price:103});const edited=await alert(late);await post('/poll');
  const delayed=await frame(100,-100);await seen(delayed);check('fixture-delayed-packet-falls-between-creation-and-edit',delayed.T>=new Date(original.createdAt).getTime()&&delayed.T<new Date(edited.updatedAt).getTime()&&delayed.T>=old.T);
  await seen(await frame(104));check('packet-from-before-edit-does-not-arm-new-settings',(await alert(late)).state===0);
  await seen(await frame(100));await frame(104);await until(async()=>(await alert(late)).state===1);check('fresh-crossing-after-delayed-packet-still-triggers',(await alert(late)).observedPrice===104);
  await clear();
 }catch(e){failure={message:e.message,stack:e.stack};}
 finally{await ctx.close();}
 return {passed:!failure,total:checks.length,checks,races,failure,scope:'Concurrent HTTP edit/cancel, real SQL and production WebSocket worker; delayed source time between create and edit'};
}
