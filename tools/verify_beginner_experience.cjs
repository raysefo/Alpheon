async page => {
 const out='C:/Users/User/.codex/visualizations/2026/10/29/01a187a9-2e68-7712-b49a-0153f4894a56/beginner-experience';
 const base='http://127.0.0.1:5199', checks=[], errors=[];
 const ctx=await page.context().browser().newContext({locale:'tr-TR',timezoneId:'Europe/Istanbul',viewport:{width:1440,height:1000}}), p=await ctx.newPage();
 p.on('pageerror',e=>errors.push(e.message));
 const check=(name,pass,detail)=>{checks.push({name,passed:!!pass,detail});if(!pass)throw new Error(name+': '+JSON.stringify(detail));};
 const go=async(path,heading)=>{await p.goto(base+'/uygulama'+path);await p.getByRole('heading',{name:heading,exact:true}).first().waitFor();};
 const choose=async()=>{await p.getByRole('button',{name:/Daha düşük riskle başla/}).click();await p.getByRole('button',{name:'Bu yaklaşımla devam et',exact:true}).click();};
 const review=()=>p.getByRole('button',{name:'Riskleri ve özeti incele',exact:true});
 const ack=()=>p.getByRole('checkbox',{name:/Sanal bakiyeyi ve hacim filtresini kontrol ettim/});
 const capital=()=>p.getByLabel('Sanal deneme bakiyesi');
 let failure;
 try {
  await go('/strateji','Strateji');
  check('initial-one-decision',await p.locator('.builder-card:visible,.next-action-card:visible,.user-comparison:visible').count()===0);
  check('initial-future-steps-disabled',await p.locator('.journey-steps button:disabled').count()===3);
  await p.screenshot({path:out+'/strategy-step1-desktop.png',fullPage:true});
  await choose(); await capital().waitFor(); await p.waitForFunction(()=>document.activeElement?.matches('.journey-heading h2')); check('step-focus-moved',true); await review().click(); await p.locator('.studio-message').filter({hasText:'en az bir'}).waitFor();
  check('empty-coins-explained',(await p.locator('.studio-message').innerText()).includes('en az bir'));
  await p.getByRole('button',{name:'Coin ara',exact:true}).click();await p.locator('.catalog-results button').first().click();
  await capital().fill('0');await capital().press('Tab');await review().click();await p.locator('.studio-message').filter({hasText:'sıfırdan büyük'}).waitFor();
  check('zero-capital-blocked',(await p.locator('.studio-message').innerText()).includes('sıfırdan büyük'));
  await capital().fill('2500');await capital().press('Tab');await review().click();await p.locator('.studio-message').filter({hasText:'kontrol ettiğini işaretle'}).waitFor();
  check('amount-review-required',(await p.locator('.studio-message').innerText()).includes('kontrol ettiğini işaretle'));
  await ack().check();await review().click();await p.locator('.strategy-review').waitFor();
  check('risk-shown-in-money',(await p.locator('.review-facts').innerText()).includes('12,50 TRY'));
  const risk=p.getByLabel('İşlem başına risk (%)');await risk.fill('1.2');await risk.press('Tab');await p.locator('.review-facts').filter({hasText:'30,00 TRY'}).waitFor();
  check('risk-summary-recalculates',(await p.locator('.review-facts').innerText()).includes('30,00 TRY'));
  check('advanced-details-closed',await p.locator('.builder-card .progressive-panel[open]').count()===0);
  await p.screenshot({path:out+'/strategy-step3-desktop.png',fullPage:true});
  await p.getByRole('button',{name:'Önceki adım',exact:true}).click();await capital().waitFor();
  check('back-preserves-capital',await capital().inputValue()==='2500');
  await capital().fill('2600');await capital().press('Tab');await p.waitForFunction(()=>![...document.querySelectorAll('label.toggle-row')].find(e=>e.textContent.includes('Sanal bakiyeyi'))?.querySelector('input')?.checked);check('balance-change-requires-review',!(await ack().isChecked()));
  await p.locator('.journey-steps button').nth(2).click();await p.locator('.studio-message').filter({hasText:'kontrol ettiğini işaretle'}).waitFor();check('step-click-cannot-skip-review',await review().isVisible());
  await ack().check();await review().click();await p.locator('.strategy-review').waitFor();
  const disclosure=p.locator('.builder-card details').filter({has:p.locator('summary').filter({hasText:'Kâr alma ve işlem kapatma ayrıntıları'})});
  await disclosure.locator('summary').focus();await p.keyboard.press('Enter');check('details-keyboard-opens',await disclosure.getAttribute('open')!==null);await p.keyboard.press('Enter');check('details-keyboard-closes',await disclosure.getAttribute('open')===null);
  await p.getByRole('button',{name:'Tüm ayarları göster',exact:true}).click();await p.locator('.mode-switch').waitFor();check('full-editor-available',await p.locator('.mode-switch').isVisible());
  await p.getByRole('button',{name:/Uzman modu/}).click();await p.getByLabel('ADX eşiği',{exact:true}).waitFor();check('expert-controls-available',await p.getByLabel('ADX eşiği',{exact:true}).isVisible());
  await p.getByRole('button',{name:'Adım adım görünüme dön',exact:true}).click();await p.locator('.mode-switch').waitFor({state:'hidden'});check('mode-switch-preserves-risk',await risk.inputValue()==='1.2');
  await p.getByRole('button',{name:'Stratejilerim ve testlerim',exact:true}).click();await p.getByRole('heading',{name:'Stratejilerim',exact:true}).waitFor();check('history-separated-from-draft',await p.locator('.builder-card:visible').count()===0&&await p.getByRole('heading',{name:'Stratejilerim',exact:true}).isVisible());
  check('failed-gates-hide-paper-start',await p.getByRole('button',{name:'Sanal denemeyi hazırla',exact:true}).count()===0);
  await p.getByRole('button',{name:'Ayarları düzenle',exact:true}).click();await capital().waitFor();check('saved-strategy-enters-coin-step',await capital().isVisible());
  await p.getByRole('button',{name:'Tüm ayarları göster',exact:true}).click();await p.locator('.natural-language-option > summary').click();
  await p.getByLabel('Strateji açıklaması').fill('Spot ve sadece long. BTC/TRY, sinyal 1 saat, risk %1.');await p.getByRole('button',{name:'Taslağı yorumla',exact:true}).click();
  await p.getByRole('button',{name:'İnceledim, forma uygula',exact:true}).click();await capital().waitFor();check('written-draft-enters-coin-review',!(await ack().isChecked()));
  await p.screenshot({path:out+'/strategy-step2-desktop.png',fullPage:true});
  const routes=[['','Genel bakış'],['/strateji','Strateji'],['/baslangic','Sanal deneme'],['/sinyaller','Sinyaller'],['/islemler','İşlemler'],['/coin-evreni','İşlem çiftleri'],['/raporlar','Raporlar'],['/ayarlar','Ayarlar'],['/bildirimler','Bildirimler'],['/ekip','Ekip'],['/abonelik','Abonelik'],['/faaliyetler','Faaliyetler'],['/sistem-sagligi','Sistem sağlığı'],['/toplam-risk','Toplam risk'],['/borsa-baglantilari','Borsa bağlantıları'],['/kayitlar','Kayıtlı oturumlar'],['/akis','Alım–satım akışı']];
  for(const width of [375,414,768,1024,1440]){
   await p.setViewportSize({width,height:1000});
   for(const [path,title] of routes){
    await go(path,title);await p.evaluate(()=>document.fonts.ready);
    const geometry=await p.evaluate(()=>({scroll:document.documentElement.scrollWidth,width:innerWidth}));
    check('page-fits-'+(path||'/')+'-'+width,geometry.scroll<=geometry.width,geometry);
    const raw=await p.locator('main').innerText();check('no-template-leak-'+(path||'/')+'-'+width,!/v@version|v\{version\./.test(raw));
    if([375,1440].includes(width)&&['/strateji','/raporlar','/ayarlar','/toplam-risk','/borsa-baglantilari','/akis'].includes(path))await p.screenshot({path:out+'/page-'+path.slice(1)+'-'+width+'.png',fullPage:true});
   }
  }
  await go('/ayarlar','Ayarlar');
  check('settings-advanced-collapsed',!(await p.getByRole('heading',{name:'TradingView',exact:true}).isVisible()));
  await p.getByText('TradingView bağlantısı — dışarıdan sinyal almak için',{exact:true}).click();await p.getByRole('heading',{name:'TradingView',exact:true}).waitFor();check('settings-advanced-opens',await p.getByRole('heading',{name:'TradingView',exact:true}).isVisible());
  await go('/raporlar','Raporlar');check('single-test-results-first',await p.getByRole('heading',{name:'Test sonuçların',exact:true}).isVisible()&&!(await p.getByRole('heading',{name:'Karşılaştırmalı sonuçlar',exact:true}).isVisible()));
  await go('/sinyaller','Sinyaller');const evidence=p.locator('.decision-timeline details').first();if(await evidence.count()){await evidence.locator('summary').click();check('signal-evidence-remains-accessible',await evidence.locator('dl').isVisible());}
  await go('/akis','Alım–satım akışı');check('flow-start-is-clear',await p.getByTestId('flow-start').isVisible()&&await p.locator('.market-chart-client canvas').count()===0);
  await p.getByTestId('flow-start').click();await p.locator('[data-testid="flow-status"][data-state="live"]').waitFor({timeout:30000});await p.locator('.market-chart-client canvas').first().waitFor({timeout:30000});
  check('flow-chart-appears-with-data',await p.locator('.market-chart-client canvas').count()>0);
  await p.getByRole('button',{name:'Durdur ve incele',exact:true}).click();await p.getByRole('button',{name:'Canlı kaydı başlat',exact:true}).waitFor();
  await p.getByText('Kayıtlı bir oturumu aç',{exact:true}).click();check('recorded-session-tools-available',await p.getByRole('button',{name:'Oturumu aç',exact:true}).isVisible());
  await p.screenshot({path:out+'/flow-recorded-desktop.png',fullPage:true});
  await p.setViewportSize({width:375,height:812});await go('/strateji','Strateji');
  await p.locator('.app-mobile-menu > summary').click();check('mobile-recordings-link-exists',await p.locator('#app-mobile-menu-nav').getByRole('link',{name:'Kayıtlı oturumlar',exact:true}).isVisible());
  await p.locator('#app-mobile-menu-nav').getByRole('link',{name:'Kayıtlı oturumlar',exact:true}).click();await p.getByRole('heading',{name:'Kayıtlı oturumlar',exact:true}).waitFor();
  check('recording-created-in-isolated-fixture',await p.locator('.recording-card').count()>0);
  check('no-browser-errors',errors.length===0,errors);
 }catch(e){failure=String(e);await p.screenshot({path:out+'/preview-failure.png',fullPage:true}).catch(()=>{});}
 finally{await ctx.close();}
 return {passed:!failure,checks,errors,failure,scope:'Real production components; explicitly synthetic read services and loopback market fixture. No real exchange orders or notifications.'};
}
