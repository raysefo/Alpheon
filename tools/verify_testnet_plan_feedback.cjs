// Run against UiPreview only. Navigate the tool page to ?e2e=denied or ?e2e=expired first.
async (page) => {
  const scenario = new URL(page.url()).searchParams.get('e2e');
  if (!['denied', 'expired'].includes(scenario)) throw new Error('Expected an explicit synthetic E2E scenario.');
  const output = 'C:/Users/User/source/repos/Alpheon/.playwright-mcp/testnet-plan-feedback';
  const context = await page.context().browser().newContext({ viewport: { width: 1440, height: 1000 }, reducedMotion: 'reduce' });
  const p = await context.newPage(), checks = [], errors = [], externalRequests = [], injectedOrigins = new Set();
  p.on('pageerror', e => errors.push(e.message));
  p.on('request', r => {
    const url = new URL(r.url());
    // Installed antivirus injects its own browser script; record it separately from app traffic.
    if (url.hostname === 'gc.kis.v2.scr.kaspersky-labs.com') { injectedOrigins.add(url.origin); return; }
    if (!r.url().startsWith('http://127.0.0.1:5199/') && !r.url().startsWith('ws://127.0.0.1:5199/')) externalRequests.push(url.origin);
  });
  const check = (name, passed) => { checks.push({ name, passed }); if (!passed) throw new Error(name); };
  let failure;
  try {
    await p.goto('http://127.0.0.1:5199/uygulama/borsa-baglantilari');
    await p.getByText('Yeni bir Binance test hesabı bağla', { exact: true }).click();
    if (scenario === 'expired') {
      const retry = p.getByRole('button', { name: 'Yeniden yükle', exact: true });
      await retry.waitFor();
      check('load-failure-hides-credential-form', await p.locator('.connection-form input').count() === 0);
      check('load-failure-does-not-leak-private-exception', !(await p.locator('body').innerText()).includes('synthetic-private-load-error'));
      await retry.click();
    }
    await p.getByRole('heading', { name: 'Binance testnet bağla', exact: true }).waitFor();
    if (scenario === 'denied') {
      check('missing-plan-explained-before-credentials', await p.getByText('Testnet bağlantısı için Profesyonel (Pro) plan gerekir.', { exact: true }).isVisible());
      check('missing-plan-hides-credential-inputs', await p.locator('.connection-form input').count() === 0);
      check('missing-plan-cannot-submit-connect', await p.getByRole('button', { name: 'Testnet hesabını doğrula ve bağla', exact: true }).count() === 0);
      await p.screenshot({ path: output + '/denied-desktop.png', fullPage: true });
      await p.setViewportSize({ width: 390, height: 844 });
      check('mobile-plan-link-visible', await p.getByRole('link', { name: 'Abonelik ve planları görüntüle →', exact: true }).isVisible());
      check('mobile-no-horizontal-overflow', await p.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
      await p.screenshot({ path: output + '/denied-mobile.png', fullPage: true });
      await p.getByRole('link', { name: 'Abonelik ve planları görüntüle →', exact: true }).click();
      await p.waitForURL('**/uygulama/abonelik');
      await p.getByRole('heading', { name: 'Abonelik', exact: true }).waitFor();
      check('subscription-link-opens-existing-page', new URL(p.url()).pathname === '/uygulama/abonelik');
    } else {
      check('entitled-market-options-preserved', (await p.getByRole('combobox', { name: /Testnet piyasası/ }).locator('option').allTextContents()).join('|') === 'Spot Testnet|USDⓈ-M Futures Testnet');
      check('credentials-remain-password-fields', await p.locator('.connection-form input[type=password]').count() === 2);
      await p.getByLabel('Hesap adı', { exact: true }).fill('Synthetic-Test');
      await p.getByLabel('Testnet API anahtarı', { exact: true }).fill('synthetic-test-key');
      await p.getByLabel('Testnet gizli anahtarı', { exact: true }).fill('synthetic-test-secret');
      await p.getByRole('button', { name: 'Testnet hesabını doğrula ve bağla', exact: true }).click();
      await p.getByText('Bu çalışma alanının planında Binance testnet bağlantısı yok.', { exact: false }).waitFor();
      const feedback = await p.locator('.connection-feedback').innerText();
      check('expired-plan-has-specific-guidance', feedback.includes('Profesyonel (Pro)') && feedback.includes('Abonelik'));
      check('expired-plan-does-not-blame-role-or-2fa', !feedback.includes('rolünüzü') && !feedback.includes('iki aşamalı'));
      check('rejected-connect-clears-both-credentials', await p.getByLabel('Testnet API anahtarı', { exact: true }).inputValue() === '' && await p.getByLabel('Testnet gizli anahtarı', { exact: true }).inputValue() === '');
      const successAttribute = await p.locator('.connection-feedback').getAttribute('data-success');
      check('rejected-connect-not-presented-as-success', successAttribute === null || successAttribute.toLowerCase() === 'false');
      await p.screenshot({ path: output + '/expired-plan.png', fullPage: true });
    }
    check('no-browser-errors', errors.length === 0);
    check('no-external-app-requests', externalRequests.length === 0);
  } catch (error) {
    failure = error.message;
    await p.screenshot({ path: output + '/' + scenario + '-failure.png', fullPage: true }).catch(() => {});
  } finally { await context.close(); }
  return { scenario, passed: !failure, checks, errors, externalRequests, browserInjectedOrigins: [...injectedOrigins], failure,
    boundary: 'Real Blazor components with synthetic services only; no real customer plan, payment, Binance credential validation or orders.' };
}
