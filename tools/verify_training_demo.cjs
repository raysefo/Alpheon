// Run with the Playwright browser_run_code_unsafe tool:
// filename: tools/verify_training_demo.cjs
// Uses the isolated UiPreview host; never submits to a production provider.
async (page) => {
  const output = 'C:/Users/User/source/repos/Alpheon/.playwright-mcp/alpheon-training-e2e';
  let videoPath, failure;
  const checks = [], errors = [], shots = [];
  const browser = page.context().browser();
  const desktop = await browser.newContext({ viewport: { width: 1440, height: 1000 }, reducedMotion: 'reduce', recordVideo: { dir: output, size: { width: 1440, height: 1000 } } });
  const p = await desktop.newPage();
  function observe(tab) { tab.on('pageerror', error => errors.push(error.message)); tab.on('console', message => { if (message.type() === 'error') errors.push(message.text()); }); }
  observe(p);
  const check = (name, passed, detail) => { if (!passed) throw new Error(name + ': ' + JSON.stringify(detail)); checks.push({ name, passed, detail }); };
  const screenshot = async (tab, name) => { await tab.evaluate(() => scrollTo(0, 0)); await tab.screenshot({ path: output + '/' + name + '.png', fullPage: true }); shots.push(name + '.png'); };
  async function noOverflow(tab, name) { const delta = await tab.evaluate(() => document.documentElement.scrollWidth - innerWidth); check(name, delta <= 0, { overflow: Math.max(0, delta) }); }
  try {
    await p.goto('http://127.0.0.1:5199/demo');
    await p.getByRole('heading', { name: 'Stratejini hazırla' }).waitFor();
    check('page-title', (await p.title()).includes('eğitim demosu'));
    check('step-gating', await p.getByRole('button', { name: '4. Farkı anla' }).isDisabled());
    await p.getByLabel('Strateji adı', { exact: true }).fill('');
    await p.getByRole('button', { name: 'Stratejiyi hazırla ve devam et' }).click();
    await p.getByRole('alert').waitFor();
    check('empty-name-blocked', (await p.getByRole('alert').innerText()).includes('Strateji adı'));
    await p.getByLabel('Strateji adı', { exact: true }).fill('Playwright trend eğitimi');
    await p.getByLabel('İşlem başına risk').selectOption('0.5');
    await p.getByRole('button', { name: 'Stratejiyi hazırla ve devam et' }).hover();
    await screenshot(p, '01-strategy');
    await noOverflow(p, 'desktop-strategy-overflow');
    await p.getByRole('button', { name: 'Stratejiyi hazırla ve devam et' }).focus();
    await p.keyboard.press('Enter');
    await p.getByRole('button', { name: 'Örnek testi çalıştır' }).click();
    await p.getByRole('heading', { name: 'Örnek işlemler' }).waitFor();
    check('backtest-filled', await p.locator('.sample-scroll tbody tr').count() === 18);
    check('risk-scales-results', (await p.locator('.demo-rule-grid').innerText()).includes('1.606,00'));
    await screenshot(p, '02-backtest');
    await p.getByRole('button', { name: 'Sanal denemeye geç' }).click();
    await p.getByRole('heading', { name: 'İşlem kararları' }).waitFor();
    check('filled-paper-signals', await p.locator('.demo-signals article').count() === 6);
    check('filled-open-positions', await p.locator('.demo-position-grid article').count() === 2);
    await p.getByText('15 kapanan sanal işlemi incele', { exact: true }).click();
    check('paper-full-ledger', await p.locator('.sample-scroll tbody tr').count() === 15);
    await screenshot(p, '03-paper');
    await p.getByRole('button', { name: 'Farkı incele' }).click();
    await p.getByTestId('drift-results').waitFor();
    check('normal-drift-math', await p.getByTestId('drift-net-difference').innerText() === '-602,50 TRY');
    await screenshot(p, '04-drift-normal');
    await p.getByLabel('Yürütme senaryosu').selectOption('costs');
    await p.getByTestId('drift-net-difference').filter({ hasText: '-1.540,00' }).waitFor();
    check('cost-stress-changes-report', await p.getByTestId('drift-net-difference').innerText() === '-1.540,00 TRY');
    await p.getByText('Kapsam ve kanıt sınırları', { exact: true }).click();
    await screenshot(p, '05-drift-cost-stress');
    await p.getByLabel('Farklı strateji sürümünü dene').check();
    await p.getByRole('alert').waitFor();
    check('mismatched-version-blocks-report', await p.getByTestId('drift-results').count() === 0 && (await p.getByRole('alert').innerText()).includes('Karşılaştırma engellendi'));
    await screenshot(p, '06-version-blocked');
    await p.getByLabel('Farklı strateji sürümünü dene').uncheck();
    await p.getByRole('button', { name: '1. Strateji' }).click();
    await p.getByLabel('İşlem başına risk').selectOption('1.5');
    await p.waitForFunction(() => [...document.querySelectorAll('.demo-steps button')].find(n => n.textContent.includes('4. Farkı anla'))?.disabled);
    check('parameter-change-invalidates-results', await p.getByRole('button', { name: '4. Farkı anla' }).isDisabled());
    await p.getByRole('button', { name: 'Demoyu sıfırla', exact: true }).click();
    await p.waitForFunction(() => document.querySelector('.demo-form input')?.value === 'Dengeli trend araştırması' && document.querySelector('.demo-form select')?.value === '1');
    check('reset-clears-state', await p.getByLabel('Strateji adı', { exact: true }).inputValue() === 'Dengeli trend araştırması' && await p.getByLabel('İşlem başına risk').inputValue() === '1');
    const other = await browser.newContext({ viewport: { width: 1440, height: 1000 } });
    try {
      await p.getByLabel('Strateji adı', { exact: true }).fill('Sadece ilk oturum');
      const q = await other.newPage(); observe(q); await q.goto('http://127.0.0.1:5199/demo'); await q.getByLabel('Strateji adı', { exact: true }).waitFor();
      check('session-isolation', await q.getByLabel('Strateji adı', { exact: true }).inputValue() === 'Dengeli trend araştırması');
    } finally { await other.close(); }
    await p.reload(); await p.getByLabel('Strateji adı', { exact: true }).waitFor();
    check('reload-resets-demo', await p.getByLabel('Strateji adı', { exact: true }).inputValue() === 'Dengeli trend araştırması');
    await p.goto('http://127.0.0.1:5199/uygulama/raporlar');
    await p.getByRole('heading', { name: 'Sapma analizi', exact: true }).waitFor();
    await p.getByLabel('Backtest koşusu').selectOption('33333333-3333-3333-3333-333333333333');
    await p.getByLabel('Paper deployment').selectOption('11111111-1111-1111-1111-111111111111');
    await p.getByRole('button', { name: 'Sapmayı hesapla' }).click(); await p.getByTestId('drift-results').waitFor();
    check('actual-reports-panel-flow', await p.getByTestId('drift-net-difference').innerText() === '-1.205,00 TRY');
    await screenshot(p, '07-reports-panel'); await noOverflow(p, 'desktop-reports-overflow');
    await p.getByLabel('Backtest koşusu').selectOption('44444444-4444-4444-4444-444444444444');
    await p.getByTestId('drift-results').waitFor({ state: 'hidden' });
    check('selection-clears-stale-report', await p.getByTestId('drift-results').count() === 0);
    await p.getByRole('button', { name: 'Sapmayı hesapla' }).click(); await p.getByRole('alert').waitFor();
    check('reports-version-guard', (await p.getByRole('alert').innerText()).includes('Strateji sürümleri farklı'));
    const mobile = await browser.newContext({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true, reducedMotion: 'reduce' });
    try {
      const m = await mobile.newPage(); observe(m); await m.goto('http://127.0.0.1:5199/demo'); await m.getByRole('heading', { name: 'Stratejini hazırla' }).waitFor();
      await screenshot(m, '08-mobile-strategy'); await noOverflow(m, 'mobile-strategy-overflow');
      const targets = await m.locator('.training-demo button, .training-demo select, .training-demo input:not([type=checkbox])').evaluateAll(nodes => nodes.map(n => ({ text: n.innerText || n.type, height: n.getBoundingClientRect().height })).filter(n => n.height < 44));
      check('mobile-touch-targets', targets.length === 0, targets);
      await m.getByRole('button', { name: 'Stratejiyi hazırla ve devam et' }).click(); await m.getByRole('button', { name: 'Örnek testi çalıştır' }).click(); await noOverflow(m, 'mobile-backtest-overflow');
      await m.getByRole('button', { name: 'Sanal denemeye geç' }).click(); await noOverflow(m, 'mobile-paper-overflow');
      await m.getByRole('button', { name: 'Farkı incele' }).click(); await m.getByTestId('drift-results').waitFor();
      await screenshot(m, '09-mobile-drift'); await noOverflow(m, 'mobile-drift-overflow');
      await m.goto('http://127.0.0.1:5199/uygulama/raporlar'); await m.getByLabel('Backtest koşusu').waitFor();
      await m.getByLabel('Backtest koşusu').selectOption('33333333-3333-3333-3333-333333333333'); await m.getByLabel('Paper deployment').selectOption('11111111-1111-1111-1111-111111111111');
      await m.getByRole('button', { name: 'Sapmayı hesapla' }).click(); await m.getByTestId('drift-results').waitFor();
      await screenshot(m, '10-mobile-reports'); await noOverflow(m, 'mobile-reports-overflow');
    } finally { await mobile.close(); }
    check('no-console-or-page-errors', errors.length === 0, errors);
  } catch (error) {
    failure = error.message;
  } finally {
    const video = p.video(); await desktop.close();
    videoPath = await video.path();
  }
  return { passed: checks.length, failure, checks, errors, output, screenshots: shots, videoPath, completedAt: new Date().toISOString() };
}
