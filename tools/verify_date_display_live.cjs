// Read-only date verification on the existing signed-in local account.
async page => {
 const base='http://127.0.0.1:5210',out='C:/Users/User/.codex/visualizations/2026/10/28/01a183d4-f13b-7b70-9f1e-a7df940967fc/recording-management-20261029';
 const p=await page.context().newPage(),checks=[],errors=[];let failure,initialIds=[];
 await p.setViewportSize({width:1440,height:1100});p.on('pageerror',e=>errors.push(e.message));
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
 const manager=async()=>{await p.goto(base+'/uygulama/kayitlar');await p.getByRole('heading',{name:'Kayıtlı oturumlar',exact:true}).waitFor();await p.getByTestId('recordings-loading').waitFor({state:'detached'});};
 try{
  await manager();initialIds=await p.locator('[data-recording-id]').evaluateAll(nodes=>nodes.map(n=>n.dataset.recordingId));check('existing-account-and-recordings-preserved',initialIds.length===6);
  check('real-date-placeholders-are-day-first',await p.getByLabel('Başlangıç tarihi',{exact:true}).getAttribute('placeholder')==='gg/aa/yyyy'&&await p.getByLabel('Bitiş tarihi',{exact:true}).getAttribute('placeholder')==='gg/aa/yyyy');
  check('real-recording-card-dates-have-slashes',(await p.locator('.recording-symbol').allTextContents()).every(x=>/\d{2}\/\d{2}\/\d{4}/.test(x)));
  await p.getByLabel('Başlangıç tarihi',{exact:true}).fill('01/02/2026');await p.waitForFunction(()=>document.querySelector('input[aria-label="Başlangıç tarihi için takvim"]')?.value==='2026-02-01');check('real-day-month-order-is-unambiguous',true);
  await p.getByRole('button',{name:'Filtreleri temizle',exact:true}).click();await p.waitForFunction(()=>document.querySelector('input[aria-label="Başlangıç tarihi"]')?.value==='');
  await p.setViewportSize({width:390,height:844});check('real-mobile-date-fields-fit',await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1));await p.screenshot({path:out+'/real-dates-390.png'});await p.setViewportSize({width:1440,height:1100});
  await p.locator('[data-recording-id]').first().getByRole('link',{name:'Grafikte aç',exact:true}).click();await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='recorded'&&Number(document.querySelector('.market-chart-client')?.dataset.sourceCandles)>3);
  check('real-flow-picker-and-status-dates-use-slashes',/\d{2}\/\d{2}\/\d{4}/.test(await p.getByLabel('Kayıtlı oturum',{exact:true}).locator('option:checked').innerText())&&/\d{2}\/\d{2}\/\d{4}/.test(await p.getByTestId('flow-status').innerText()));
  await p.waitForFunction(()=>/\d{2}\/\d{2}\/\d{4}/.test(document.querySelector('.market-chart-client')?.innerText||''));check('real-chart-dates-use-day-first-helper',!/\d{2}\.\d{2}\.\d{4}/.test(await p.locator('.market-chart-client').first().innerText()));
  await p.goto(base+'/uygulama/ayarlar');await p.getByText('31/08/2026',{exact:true}).waitFor();check('settings-date-example-updated',true);
  await manager();const finalIds=await p.locator('[data-recording-id]').evaluateAll(nodes=>nodes.map(n=>n.dataset.recordingId));check('read-only-date-check-keeps-all-old-records',JSON.stringify(initialIds.sort())===JSON.stringify(finalIds.sort()));check('no-real-date-browser-errors',errors.length===0,errors);await p.screenshot({path:out+'/real-dates-1440.png'});await p.bringToFront();
 }catch(error){failure={message:error.message,stack:error.stack};await p.screenshot({path:out+'/real-date-failure.png',fullPage:true}).catch(()=>{});}
 return{passed:!failure,checks,errors,failure,existingRecords:initialIds.length,boundary:'Existing authenticated local account, real saved files and final local runtime. Date filters and navigation only; no record edits, deletions, messages, backtest queue or orders.'};
}
