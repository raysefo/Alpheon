async page => {
 const out='C:/Users/User/.codex/visualizations/2026/10/29/01a187a9-2e68-7712-b49a-0153f4894a56/usability-refinement';
 const base='http://127.0.0.1:5199',checks=[],errors=[];
 const ctx=await page.context().browser().newContext({locale:'tr-TR',timezoneId:'Europe/Istanbul',viewport:{width:1440,height:1000}}),p=await ctx.newPage();
 p.on('pageerror',e=>errors.push(e.message));
 const check=(name,passed,detail)=>{checks.push({name,passed:!!passed,detail});if(!passed)throw new Error(name+': '+JSON.stringify(detail));};
 const mode=async(area,value)=>{const r=await ctx.request.post(base+'/usability-evidence/'+area+'/'+value);if(!r.ok())throw new Error('Fixture unavailable: '+r.status());};
 const go=async route=>{await p.goto(base+'/uygulama/'+route);await p.locator('main h1').waitFor();await p.waitForTimeout(250);};
 const body=()=>p.locator('main').innerText();
 let failure;
 try{
  for(const area of ['trades','signals','notifications','deployments','health'])await mode(area,'normal');
  await go('islemler');await p.locator('table tbody tr').first().waitFor();
  check('trade-codes-explained',!(await body()).match(/ENTRY|PARTIAL_TP1|STOP_LOSS_EXIT|TRAILING_STOP_EXIT|TIME_EXIT/));
  check('partial-exit-and-direction-visible',(await body()).includes('İlk kâr hedefinde kısmen kapandı')&&(await body()).includes('Düşüş'));
  const search=p.getByRole('searchbox',{name:'İşlem ara'});
  await search.fill('kâr hedefi');await p.waitForFunction(()=>document.querySelectorAll('table tbody tr').length===1);check('search-uses-turkish-explanation',await p.locator('table tbody tr').count()===1);
  await p.getByRole('button',{name:'Filtreleri temizle',exact:true}).click();await p.waitForFunction(()=>document.querySelectorAll('table tbody tr').length===5);check('clear-restores-all-trades',true);
  await p.getByRole('combobox',{name:'İşlem yönü',exact:true}).selectOption('SHORT');await p.waitForFunction(()=>document.querySelectorAll('table tbody tr').length===2);check('direction-filter-preserved',true);
  await search.fill('olmayan-coin');await p.getByText('Aramana uyan işlem yok.',{exact:true}).waitFor();check('filtered-empty-distinguished',!await p.getByRole('link',{name:'Sanal denemeyi kontrol et'}).count());
  await p.getByRole('button',{name:'Filtreleri temizle',exact:true}).click();
  await mode('trades','empty');await go('islemler');await p.getByText('Henüz işlem oluşmadı.',{exact:true}).waitFor();check('first-trade-next-action',await p.getByRole('link',{name:'Sanal denemeyi kontrol et'}).getAttribute('href')==='/uygulama/baslangic');
  await mode('trades','fail');await go('islemler');await p.getByText('İşlemler yüklenemedi.',{exact:true}).waitFor();check('trade-error-not-empty',!(await body()).includes('Henüz işlem oluşmadı.'));
  await mode('trades','normal');await p.getByRole('button',{name:'Yeniden dene',exact:true}).click();await p.locator('table tbody tr').first().waitFor();check('trade-error-recovery',await p.locator('table tbody tr').count()===5);
  await go('sinyaller');await p.getByText('Alış ve satış fiyatları arasındaki fark fazla.',{exact:true}).waitFor();check('lowercase-signal-reason-explained',true);
  const chartLink=p.locator('.decision-chart-link').first();check('signal-retains-time-link',/symbol=.+&at=\d+/.test(await chartLink.getAttribute('href')));
  await mode('signals','fail');await go('sinyaller');await p.getByText('Kararlar yüklenemedi.',{exact:true}).waitFor();check('signal-error-not-empty',!(await body()).includes('Henüz bir işlem kararı yok.'));
  await mode('signals','normal');await p.getByRole('button',{name:'Yeniden dene',exact:true}).click();await p.locator('.decision-chart-link').first().waitFor();check('signal-error-recovery',true);
  await mode('notifications','fail');await go('bildirimler');await p.getByText('Bildirim tercihleri yüklenemedi.',{exact:true}).waitFor();check('failed-load-does-not-show-default-controls',await p.locator('.notification-toggle').count()===0);
  await mode('notifications','normal');await p.getByRole('button',{name:'Yeniden dene',exact:true}).click();await p.getByRole('button',{name:'Fiyat alarmı',exact:true}).waitFor();check('notification-load-recovery',await p.locator('.notification-toggle').count()===9);
  check('separate-save-explanations',(await body()).includes('hemen kaydedilir')&&(await body()).includes('“Zaman ayarlarını kaydet” ile uygulanır'));
  const priceToggle=p.getByRole('button',{name:'Fiyat alarmı',exact:true}),initial=await priceToggle.getAttribute('aria-pressed');
  check('text-and-accessible-toggle-state',(await priceToggle.innerText()).trim()==='Açık'&&initial==='true');
  await mode('notifications','slow');await priceToggle.click();await p.getByText('Kaydediliyor…',{exact:true}).waitFor();
  check('repeat-writes-disabled',await priceToggle.isDisabled()&&await p.getByRole('button',{name:'Zaman ayarlarını kaydet',exact:true}).isDisabled());
  await p.getByText('Değişiklik kaydedilemedi; önceki tercih korundu. Yeniden deneyebilirsin.',{exact:true}).waitFor();check('failed-toggle-rolls-back',await priceToggle.getAttribute('aria-pressed')===initial);
  check('failure-is-next-to-toggle',await p.locator('.notification-events .notification-feedback[data-success="false"]').count()===1);
  await p.getByLabel('Saat dilimi',{exact:true}).selectOption('UTC');await p.getByText('Bu bölümdeki saatler ve 09.00 özetleri UTC saatine göredir.',{exact:true}).waitFor();check('timezone-help-updates',!(await body()).includes('09.00 özetleri İstanbul'));
  await p.getByLabel('Sessiz saat başlangıcı',{exact:true}).fill('22:00');await p.getByRole('button',{name:'Zaman ayarlarını kaydet',exact:true}).click();await p.locator('.delivery-card .notification-feedback').filter({hasText:'birlikte seç'}).waitFor();check('quiet-hours-pair-validation',true);
  await p.getByLabel('Sessiz saat bitişi',{exact:true}).fill('22:00');await p.getByText('Başlangıç ve bitiş aynı olduğu için sessiz saat uygulanmaz.',{exact:true}).waitFor();check('equal-quiet-hours-explained',true);
  await p.getByRole('button',{name:'Sessiz saatleri kaldır',exact:true}).click();check('quiet-hours-clearable',await p.getByLabel('Sessiz saat başlangıcı',{exact:true}).inputValue()===''&&await p.getByLabel('Sessiz saat bitişi',{exact:true}).inputValue()==='');
  const help=p.locator('.delivery-card summary');await help.focus();await p.keyboard.press('Enter');check('notification-details-keyboard',await p.locator('.delivery-card details').getAttribute('open')!==null);
  await mode('notifications','normal');
  await go('baslangic');await p.getByRole('heading',{name:'Denemeler duraklatılmış.',exact:true}).waitFor();check('paused-is-not-running',(await body()).includes('0 ÇALIŞAN')|| (await body()).includes('0 çalışan'));
  check('connection-is-readable',(await body()).includes('Bağlı')&&!(await body()).includes('connected'));
  await p.getByText('Denemelerin durumunu göster',{exact:true}).click();check('modes-and-paused-state-explained',(await body()).includes('Borsa test hesabı · Duraklatıldı'));
  await p.getByRole('button',{name:'Acil durdurmayı hazırla',exact:true}).click();await p.getByRole('button',{name:'Evet, durdur',exact:true}).waitFor();check('stop-requires-second-confirmation',await p.getByRole('button',{name:'Evet, durdur',exact:true}).evaluate(e=>e===document.activeElement));
  check('stop-scope-includes-test-accounts',(await p.locator('.engine-stop-confirm').innerText()).includes('borsa test denemeleri'));
  await p.getByRole('button',{name:'Vazgeç',exact:true}).click();check('stop-can-be-cancelled',await p.locator('.engine-stop-confirm').count()===0);
  for(const [state,title] of [['ready','Denemeler başlatılmayı bekliyor.'],['starting','Denemeler başlatılmayı bekliyor.'],['running','Denemen çalışıyor.'],['empty','İlk sanal denemeni hazırla.']]){
   await mode('deployments',state);await p.getByRole('button',{name:'Durumu yenile',exact:true}).click();await p.getByRole('heading',{name:title,exact:true}).waitFor();check('deployment-state-'+state,true);
  }
  await mode('health','fail');await p.getByRole('button',{name:'Durumu yenile',exact:true}).click();await p.getByRole('heading',{name:'Deneme durumu okunamadı.',exact:true}).waitFor();check('unknown-state-not-presented-as-empty',true);
  await mode('health','normal');await mode('deployments','normal');await p.getByRole('button',{name:'Durumu yenile',exact:true}).click();await p.getByRole('heading',{name:'Denemeler duraklatılmış.',exact:true}).waitFor();check('status-error-recovery',true);
  await go('faaliyetler');await p.getByText('Geçmiş veri testi sıraya alındı',{exact:true}).waitFor();check('activity-codes-explained',!(await body()).match(/deployment|pending|succeeded|snapshot/));
  const ref=p.locator('.activity-reference').first();check('support-code-optional',await ref.getAttribute('open')===null);await ref.locator('summary').focus();await p.keyboard.press('Enter');check('support-code-retained',(await ref.innerText()).includes('synthetic-correlation'));
  await p.getByLabel('Sonuç',{exact:true}).selectOption('Failed');await p.getByText('Bu sonuç için kayıt yok',{exact:true}).waitFor();await p.getByRole('button',{name:'Tüm sonuçları göster',exact:true}).click();await p.getByText('Geçmiş veri testi sıraya alındı',{exact:true}).waitFor();check('activity-empty-filter-recovery',true);
  await go('kayitlar');await p.getByRole('link',{name:'İlk kaydını oluştur',exact:true}).waitFor();check('recording-empty-next-step',true);
  await p.getByRole('link',{name:'İlk kaydını oluştur',exact:true}).click();await p.getByRole('button',{name:'Canlı kaydı başlat',exact:true}).click();await p.locator('[data-testid="flow-status"][data-state="live"]').waitFor();
  await p.getByRole('button',{name:'Durdur ve incele',exact:true}).click();await p.locator('[data-testid="flow-status"][data-state="stopped"]').waitFor();
  await go('kayitlar');await p.locator('.recording-card').first().waitFor();check('recording-stats-optional',await p.locator('.recording-card details[open]').count()===0);
  check('integrity-remains-visible',await p.locator('.recording-badge').first().isVisible());
  await p.locator('.recording-card summary').first().click();check('recording-details-retained',(await p.locator('.recording-card').first().innerText()).includes('Alım–satım emir listesi kesintisi'));
  await p.getByRole('searchbox',{name:'Ad veya not ara',exact:true}).fill('bulunmayan-oturum');await p.getByRole('button',{name:'Tüm kayıtları göster',exact:true}).click();await p.locator('.recording-card').first().waitFor();check('recording-filter-recovery',true);
  for(const route of ['bildirimler','islemler','sinyaller','baslangic','kayitlar','faaliyetler']){
   await go(route);
   for(const width of [375,414,768,1024,1440]){
    await p.setViewportSize({width,height:950});await p.waitForTimeout(80);
    check(route+'-fits-'+width,await p.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1));
    const controls=await p.locator('main input:visible, main select:visible').evaluateAll(es=>es.map(e=>({font:parseFloat(getComputedStyle(e).fontSize),height:e.getBoundingClientRect().height})));
    check(route+'-readable-inputs-'+width,controls.every(e=>e.font>=16&&e.height>=44),controls);
    if([375,1440].includes(width))await p.screenshot({path:out+'/'+route+'-'+width+'.png',fullPage:true});
   }
  }
  await p.setViewportSize({width:375,height:812});await go('islemler');
  check('mobile-has-action-direction-and-reason',(await body()).includes('İlk kâr hedefinde kısmen kapandı')&&!(await body()).match(/LONG|SHORT/));
  const costs=p.locator('.mobile-data-card details').first();await costs.locator('summary').focus();await p.keyboard.press('Enter');check('mobile-costs-accessible',await costs.getAttribute('open')!==null&&(await costs.innerText()).includes('12,00 TRY'));
  await go('bildirimler');const sizes=await p.locator('.notification-toggle').evaluateAll(es=>es.map(e=>({w:e.getBoundingClientRect().width,h:e.getBoundingClientRect().height})));check('toggle-touch-targets',sizes.every(e=>e.w>=44&&e.h>=44),sizes);
  await p.getByRole('button',{name:'Fiyat alarmı',exact:true}).click();await p.locator('.notification-events .notification-feedback').waitFor();await p.screenshot({path:out+'/notification-error-mobile.png',fullPage:true});
  check('no-private-errors-leaked',!(await body()).includes('synthetic-private'));
  check('no-browser-errors',errors.length===0,errors);
 }catch(e){failure=String(e);await p.screenshot({path:out+'/preview-failure.png',fullPage:true}).catch(()=>{});}
 finally{await ctx.close();}
 return {passed:!failure,checks,errors,failure};
}
