async page => {
 const ctx=await page.context().browser().newContext({viewport:{width:1440,height:1100}}),p=await ctx.newPage(),api='http://127.0.0.1:5225';
 const post=async(path,data={})=>{const r=await ctx.request.post(api+path,{data});if(!r.ok())throw new Error(path+':'+r.status());const t=await r.text();return t?JSON.parse(t):null;};
 try {
  await p.goto('http://127.0.0.1:5224/Account/Login');const password=await p.evaluate(()=>crypto.randomUUID()+crypto.randomUUID()+'aA1!');const a=await post('/provision',{tag:'A',password});await post('/provision',{tag:'B',password});
  await p.locator('[name="Input.Email"]').fill(a.email);await p.locator('[name="Input.Password"]').fill(password);await p.getByRole('button',{name:'Giriş yap',exact:true}).click();await p.waitForURL(u=>!u.pathname.includes('/Login'));await p.goto('http://127.0.0.1:5224/uygulama/akis');
  await post('/flow/setup',{mode:'once-503'});const at=Date.now();await p.getByRole('button',{name:'Canlı kaydı başlat',exact:true}).click();await p.locator('.flow-error').waitFor();
  const flow=await(await ctx.request.get(api+'/flow/state')).json();await p.screenshot({path:'C:/Users/User/.codex/visualizations/2026/10/28/01a183d4-f13b-7b70-9f1e-a7df940967fc/flow-start-20261029/baseline-start-503.png'});
  return {reproduced:flow.source.calls===1&&flow.source.files.length===0,elapsedMs:Date.now()-at,requests:flow.source.requests,files:flow.source.files,error:await p.locator('.flow-error').innerText(),state:await p.locator('[data-testid=flow-status]').getAttribute('data-state'),boundary:'Real Web/Identity/SQL and HTTP 503 on first metadata GET; production source unchanged.'};
 } finally {await ctx.close();}
}
