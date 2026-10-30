// Existing signed-in Chrome account. Only a newly created verification journal is edited/deleted.
async page => {
 const out='C:/Users/User/.codex/visualizations/2026/10/28/01a183d4-f13b-7b70-9f1e-a7df940967fc/recording-management-20261029',base='http://127.0.0.1:5210';
 const p=await page.context().newPage(),checks=[],errors=[];let failure,createdId,previousIds=[],downloadName;
 p.on('pageerror',error=>errors.push(error.message));await p.setViewportSize({width:1440,height:1100});
 const check=(name,passed,detail)=>{checks.push({name,passed,detail});if(!passed)throw new Error(name);};
 const manager=async()=>{await p.goto(base+'/uygulama/kayitlar');await p.getByRole('heading',{name:'Kayıtlı oturumlar',exact:true}).waitFor();await p.getByTestId('recordings-loading').waitFor({state:'detached'});};
 const ids=()=>p.locator('[data-recording-id]').evaluateAll(elements=>elements.map(el=>el.dataset.recordingId));
 const card=id=>p.locator('[data-recording-id="'+id+'"]');
 try{
  await manager();previousIds=await ids();check('real-user-existing-recordings-visible',previousIds.length>0,{count:previousIds.length});
  const states=await p.locator('[data-recording-id]').evaluateAll(elements=>elements.map(el=>({id:el.dataset.recordingId,integrity:el.dataset.integrity})));
  check('existing-real-journals-pass-full-reader',states.every(x=>['verified','gaps'].includes(x.integrity)),states);
  await p.getByRole('link',{name:'Canlı akışa git',exact:true}).click();await p.waitForFunction(()=>document.querySelector('.market-chart-client')?.dataset.chartReady==='true');await p.getByLabel('Akış sembolü',{exact:true}).selectOption('SOLUSDT');await p.getByTestId('flow-start').click();
  await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='live'&&Number(document.querySelector('.market-chart-client')?.dataset.sourceCandles)>3,null,{timeout:35000});check('actual-public-market-capture-starts',true,await p.getByTestId('flow-status').innerText());
  await p.getByRole('button',{name:'Durdur ve incele',exact:true}).click();await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='stopped');await manager();
  const created=(await ids()).filter(id=>!previousIds.includes(id));check('one-new-verification-journal',created.length===1,created);createdId=created[0];
  await card(createdId).getByRole('button',{name:'Adı ve notu düzenle',exact:true}).click();const name='Doğrulama · 29 Ekim',note='Kayıt yönetimi gerçek kullanım kontrolü.\nSOLUSDT örnek oturumu.';await p.getByLabel('Oturum adı',{exact:true}).fill(name);await p.getByLabel('Oturum notu',{exact:true}).fill(note);await p.getByRole('button',{name:'Değişiklikleri kaydet',exact:true}).click();await p.locator('.recording-editor').waitFor({state:'detached'});
  check('real-name-note-saved',await card(createdId).locator('h2').innerText()===name&&await card(createdId).locator('.recording-note').innerText()===note);
  await p.reload();await p.getByTestId('recordings-loading').waitFor({state:'detached'});check('real-name-note-survive-page-reload',await card(createdId).locator('h2').innerText()===name);
  await p.screenshot({path:out+'/real-recording-management.png'});
  const downloadWait=p.waitForEvent('download');await card(createdId).getByRole('button',{name:'Dışa aktar',exact:true}).click();const download=await downloadWait;downloadName=download.suggestedFilename();await download.saveAs(out+'/live-session-export.zip');await p.getByText('ZIP dosyası indirmeye hazırlandı.').waitFor();check('real-journal-zip-downloaded',downloadName.endsWith('.zip')&&await download.failure()===null);
  await card(createdId).getByRole('link',{name:'Grafikte aç',exact:true}).click();await p.waitForFunction(()=>document.querySelector('[data-testid=flow-status]')?.dataset.state==='recorded'&&Number(document.querySelector('.market-chart-client')?.dataset.sourceCandles)>3);
  check('named-real-record-reopens-in-chart-and-picker',(await p.getByLabel('Kayıtlı oturum',{exact:true}).locator('option:checked').innerText()).startsWith(name));await manager();
  await card(createdId).getByRole('button',{name:'Sil',exact:true}).click();await p.getByRole('button',{name:'Vazgeç',exact:true}).click();await p.locator('.recording-confirm').waitFor({state:'detached'});check('real-delete-cancel-keeps-new-journal',await card(createdId).count()===1);
  if(previousIds.includes(createdId))throw new Error('Refusing to delete pre-existing journal');
  await card(createdId).getByRole('button',{name:'Sil',exact:true}).click();await p.getByRole('button',{name:'Evet, kalıcı olarak sil',exact:true}).click();await card(createdId).waitFor({state:'detached'});check('only-new-verification-journal-removed',JSON.stringify((await ids()).sort())===JSON.stringify([...previousIds].sort()));
  check('no-real-browser-errors',errors.length===0,errors);await p.screenshot({path:out+'/real-original-recordings-preserved.png'});
 }catch(error){failure={message:error.message,stack:error.stack};await p.screenshot({path:out+'/real-recording-management-failure.png',fullPage:true}).catch(()=>{});}
 finally{const stop=p.getByRole('button',{name:'Durdur ve incele',exact:true});if(await stop.count()&&await stop.isEnabled())await stop.click().catch(()=>{});}
 return{passed:!failure,checks,errors,failure,createdId,previousIds,downloadName,boundary:'Real signed-in Chrome account and normal local application, public Binance and real local files. Existing files are read only; only this run\'s new journal and metadata are deleted through explicit UI confirmation. No messages or orders.'};
}
