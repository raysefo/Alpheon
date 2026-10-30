// Run only after the successful live run and independent disk/ZIP audit.
async page => {
 const p=page,out='C:/Users/User/.codex/visualizations/2026/10/28/01a183d4-f13b-7b70-9f1e-a7df940967fc/replay-bookmarks-20261029',base='http://127.0.0.1:5210',run=await p.evaluate(()=>globalThis.__bookmarkRealRun),checks=[];let failure;
 const check=(name,passed)=>{checks.push({name,passed});if(!passed)throw new Error(name);};
 if(!run?.createdId||!/^[a-f0-9]{32}$/.test(run.createdId)||run.previousIds.includes(run.createdId))throw new Error('Missing task-owned live-run identity');
 const card=()=>p.locator('[data-recording-id="'+run.createdId+'"]'),root=()=>p.locator('[data-chart-slot=primary] .market-chart-client'),dlg=()=>root().locator('.market-bookmark-dialog:visible');
 try{
  await card().getByRole('link',{name:'Grafikte aç',exact:true}).click();await root().locator('.bookmark-row').waitFor();check('cleanup-target-is-only-created-bookmark',await root().locator('.bookmark-row').count()===1&&await root().locator('.bookmark-row').getAttribute('data-bookmark-id')===run.bookmark.id);
  await root().getByRole('button',{name:'Sil',exact:true}).click();await dlg().getByRole('button',{name:'Vazgeç',exact:true}).press('Escape');await dlg().waitFor({state:'detached'});check('real-bookmark-delete-cancel-keeps-note',await root().getByText(run.bookmark.note,{exact:true}).isVisible());
  await root().getByRole('button',{name:'Sil',exact:true}).click();await dlg().getByRole('button',{name:'Evet, yer imini sil',exact:true}).click();await root().locator('.bookmark-row').waitFor({state:'detached'});check('real-confirmed-delete-removes-only-bookmark',await p.getByTestId('flow-status').getAttribute('data-state')==='recorded');
  await p.goto(base+'/uygulama/kayitlar');await p.getByRole('heading',{name:'Kayıtlı oturumlar',exact:true}).waitFor();await p.getByTestId('recordings-loading').waitFor({state:'detached'});await card().waitFor();check('real-bookmark-delete-keeps-journal-and-session-note',await card().count()===1&&(await card().innerText()).includes('Yalnız bu deneme kaydı kontrol sonunda kaldırılacak.'));
  await card().getByRole('button',{name:'Sil',exact:true}).click();await p.getByRole('button',{name:'Evet, kalıcı olarak sil',exact:true}).click();await card().waitFor({state:'detached'});const current=await p.locator('[data-recording-id]').evaluateAll(es=>es.map(e=>e.dataset.recordingId));check('only-task-created-real-journal-removed',JSON.stringify(current.sort())===JSON.stringify([...run.previousIds].sort()));await p.screenshot({path:out+'/real-original-recordings-preserved.png'});
 }catch(e){failure={message:e.message,stack:e.stack};await p.screenshot({path:out+'/real-bookmark-cleanup-failure.png',fullPage:true}).catch(()=>{});}
 return {passed:!failure,checks,failure,createdId:run.createdId,previousIds:run.previousIds,cleanupPending:!!failure};
}
