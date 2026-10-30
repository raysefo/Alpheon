// Full production widgets with explicit stored-state and context mutations; no unit-test harness.
async page => {
 const out='C:/Users/User/source/repos/Alpheon/.playwright-mcp/drawings-evidence',context=await page.context().browser().newContext({viewport:{width:1440,height:1800},timezoneId:'Europe/Istanbul'}),p=await context.newPage(),checks=[],errors=[];
 p.on('pageerror',e=>errors.push(e.message));const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};let failure;
 try{
  await p.goto('http://127.0.0.1:5199/akis-dogrulama');await p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true');
  const snapshot=await(await p.request.get('http://127.0.0.1:5199/flow-evidence/snapshot')).json();
  const edges=await p.evaluate(async snapshot=>{
   const {create}=await import('/Components/MarketChart.razor.js'),base={symbol:'SOLUSDT',asset:'USDT',drawingScope:'drawing-e2e-owner-a:record-a',candles:snapshot.candles.map(c=>({...c,time:Date.parse(c.timestamp)/1000})),flow:snapshot.flow.map(f=>({...f,time:Date.parse(f.timestamp)/1000})),trades:[],positions:[]};
   const key=data=>'alpheon:drawings:v1:'+JSON.stringify([data.drawingScope||'',data.symbol,data.asset]),model={id:'known-line',type:'horizontal',a:{time:base.candles[10].time,price:101.88}},trend={id:'known-trend',type:'trend',a:{time:base.candles[4].time,price:101.8},b:{time:base.candles[20].time,price:101.94}};
   const mount=data=>{const shell=document.querySelector('.market-chart').cloneNode(false),host=document.createElement('div');shell.append(host);document.body.append(shell);const widget=create(host,data);return{widget,host,shell};};
   const tick=()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))),view=m=>({count:m.host.querySelector('.market-drawings').dataset.count,labels:m.host.querySelector('.market-drawings').dataset.priceLabels,storage:m.host.querySelector('.market-drawings').dataset.storage,mode:m.host.querySelector('.market-drawings').dataset.mode,selected:m.host.querySelector('.market-drawings').dataset.selected,draw:JSON.parse(m.host.querySelector('.drawing-overlay').dataset.rendered),message:m.host.querySelector('[data-draw-storage]').textContent});
   localStorage.setItem(key(base),JSON.stringify({version:1,items:[model,trend]}));const a=mount(base);await tick();const seeded=view(a);
   const variants=[{...base,drawingScope:'drawing-e2e-owner-b:record-a'},{...base,drawingScope:'drawing-e2e-owner-a:record-b'},{...base,symbol:'OTHER'},{...base,asset:'TRY'}],isolation=[];
   for(const data of variants){a.widget.update(data);await tick();isolation.push(view(a).count==='0');a.widget.update(base);await tick();isolation.push(view(a).count==='2');}
   const b=mount({...base,drawingScope:'drawing-e2e-second-widget'});await tick();const twoWidgets=view(a).count==='2'&&view(b).count==='0';
   // Endpoint in future hides the entire trend, including selection/list; no model rewrite.
   const list=a.host.querySelector('[data-draw-list]');list.value=trend.id;list.dispatchEvent(new Event('change',{bubbles:true}));await tick();a.host.querySelector('[data-command=replay]').click();const slider=a.host.querySelector('[data-control=cursor]');slider.value='10';slider.dispatchEvent(new Event('input',{bubbles:true}));await tick();const replay=view(a),options=[...list.options].map(o=>o.textContent),rawBefore=localStorage.getItem(key(base));
   a.host.querySelector('[data-command=reset]').click();await tick();const restored=view(a),rawAfter=localStorage.getItem(key(base));
   const malformed=[];for(const [index,raw] of ['{bad',JSON.stringify({version:99,items:[model]}),JSON.stringify({version:1,items:[model,model]}),JSON.stringify({version:1,items:[{...model,a:{time:model.a.time,price:-1}}]}),JSON.stringify({version:1,items:[{...trend,b:{...trend.a}}]}),'x'.repeat(32769),JSON.stringify({version:1,items:Array.from({length:33},(_,i)=>({...model,id:'too-many-'+i}))})].entries()){
    const data={...base,drawingScope:'drawing-e2e-invalid-'+index};localStorage.setItem(key(data),raw);a.widget.update(data);await tick();malformed.push({state:view(a).storage,count:view(a).count,unchanged:localStorage.getItem(key(data))===raw});
   }
   const storagePrototype=Storage.prototype,readOriginal=storagePrototype.getItem,writeOriginal=storagePrototype.setItem;
   storagePrototype.getItem=function(){throw new DOMException('blocked','SecurityError');};a.widget.update({...base,drawingScope:'drawing-e2e-blocked'});await tick();const blocked=view(a);storagePrototype.getItem=readOriginal;
   a.widget.update(base);await tick();list.value=model.id;list.dispatchEvent(new Event('change',{bubbles:true}));await tick();const beforeQuota=localStorage.getItem(key(base));storagePrototype.setItem=function(){throw new DOMException('full','QuotaExceededError');};a.host.querySelector('[data-draw-price=a]').value='101.91';a.host.querySelector('[data-draw-save]').click();await tick();const quota=view(a),quotaUnchanged=localStorage.getItem(key(base))===beforeQuota;storagePrototype.setItem=writeOriginal;
   const dense={...base,drawingScope:'drawing-e2e-limit'};localStorage.setItem(key(dense),JSON.stringify({version:1,items:Array.from({length:32},(_,i)=>({...model,id:'line-'+i,a:{...model.a,price:101.8+i*.001}}))}));a.widget.update(dense);await tick();const limit={state:view(a),disabled:[...a.host.querySelectorAll('[data-draw-tool]')].every(e=>e.disabled)};const selection=a.host.querySelector('[data-draw-list]');selection.value='line-0';selection.dispatchEvent(new Event('change',{bubbles:true}));await tick();a.host.querySelector('[data-draw-delete]').click();await tick();const recovered=view(a).count==='31'&&[...a.host.querySelectorAll('[data-draw-tool]')].every(e=>!e.disabled);
   a.widget.update({...base,drawingScope:null});await tick();const noScope=view(a);a.host.querySelector('[data-draw-tool=trend]').click();await tick();a.widget.update({...base,drawingScope:null,candles:[],flow:[]});await tick();const empty=view(a);
   a.widget.dispose();b.widget.dispose();const disposed=a.host.querySelectorAll('.drawing-overlay').length===0&&a.host.querySelector('.market-drawings').dataset.state==='disposed';a.shell.remove();b.shell.remove();
   return{seeded,isolation,twoWidgets,replay,options,restored,rawBefore,rawAfter,malformed,blocked,quota,quotaUnchanged,limit,recovered,noScope,empty,disposed};
  },snapshot);
  check('valid-versioned-browser-state-restores-both-types',edges.seeded.count==='2'&&edges.seeded.labels==='1');
  check('owner-record-symbol-asset-contexts-isolated',edges.isolation.every(Boolean),edges.isolation);
  check('two-mounted-widgets-have-independent-state',edges.twoWidgets);
  check('future-endpoint-hides-entire-trend-and-selection',edges.replay.count==='1'&&edges.replay.draw[0].type==='horizontal'&&edges.replay.selected===''&&edges.options.length===2&&!edges.options.join(' ').includes('Trend çizgisi'));
  check('Replay-never-rewrites-saved-annotations',edges.restored.count==='2'&&edges.rawBefore===edges.rawAfter);
  check('invalid-json-schema-size-duplicates-prices-preserved',edges.malformed.every(r=>r.state==='unavailable'&&r.count==='0'&&r.unchanged),edges.malformed);
  check('blocked-storage-graceful-status',edges.blocked.storage==='unavailable'&&edges.blocked.count==='0'&&edges.blocked.message.includes('saklanmıyor'));
  check('quota-failure-retains-memory-and-original-record',edges.quota.draw.some(d=>d.a.price===101.91)&&edges.quotaUnchanged&&edges.quota.message.includes('saklanamadı'));
  check('32-drawing-limit-and-delete-recovery',edges.limit.state.count==='32'&&edges.limit.disabled&&edges.recovered);
  check('missing-owner-context-uses-memory-only',edges.noScope.storage==='memory'&&edges.noScope.message.includes('açık sayfada'));
  check('empty-data-cancels-mode-and-clears-labels',edges.empty.count==='0'&&edges.empty.labels==='0'&&edges.empty.mode==='idle');
  check('dispose-removes-overlay-and-listeners',edges.disposed);check('no-browser-errors',errors.length===0,errors);
 }catch(e){failure=e.message;await p.screenshot({path:out+'/edges-failure.png',fullPage:true}).catch(()=>{});}
 await context.close();return{passed:!failure,checks,errors,failure,boundary:'Full production chart widgets in a browser with explicitly seeded/invalid localStorage, simulated owners/records and storage exceptions; not production authentication or cross-device synchronization.'};
}
