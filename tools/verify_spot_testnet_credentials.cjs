// Browser -> production Blazor form -> production credential validator -> synthetic HTTP only.
async (page) => {
  const output = 'C:/Users/User/source/repos/Alpheon/.playwright-mcp/testnet-withdrawal-feedback';
  const context = await page.context().browser().newContext({ viewport: { width: 1440, height: 1000 }, reducedMotion: 'reduce' });
  const p = await context.newPage(), checks = [], errors = [];
  p.on('pageerror', e => errors.push(e.message));
  const check = (name, passed) => { checks.push({ name, passed }); if (!passed) throw new Error(name); };
  const evidence = async () => await (await p.request.get('http://127.0.0.1:5199/testnet-credential-evidence')).json();
  const submit = async (key, market, expected, success) => {
    await p.getByLabel('Hesap adı', { exact: true }).fill('Synthetic ' + key);
    await p.getByRole('combobox', { name: /Testnet piyasası/ }).selectOption(market);
    await p.getByLabel('Testnet API anahtarı', { exact: true }).fill(key);
    await p.getByLabel('Testnet gizli anahtarı', { exact: true }).fill('synthetic-secret');
    await p.getByRole('button', { name: 'Testnet hesabını doğrula ve bağla', exact: true }).click();
    await p.waitForFunction(({ expected }) => {
      const fields = [...document.querySelectorAll('.connection-form input[type=password]')];
      return document.querySelector('.connection-feedback')?.textContent.includes(expected) && fields.length === 2 && fields.every(e => e.value === '');
    }, { expected });
    const message = await p.locator('.connection-feedback').innerText();
    check(market + '-' + key + '-expected-result', message.includes(expected));
    check(market + '-' + key + '-feedback-state-matches-result', await p.locator('.connection-feedback').getAttribute('data-success') === String(success));
    check(market + '-' + key + '-credentials-cleared', await p.getByLabel('Testnet API anahtarı', { exact: true }).inputValue() === '' && await p.getByLabel('Testnet gizli anahtarı', { exact: true }).inputValue() === '');
    if (success) {
      check(market + '-' + key + '-connected-account-visible', await p.locator('.connection-list').getByText('Synthetic ' + key, { exact: true }).isVisible());
    } else {
      check(market + '-' + key + '-no-failed-account-persisted', await p.locator('.connection-list').getByText('Synthetic ' + key, { exact: true }).count() === 0);
    }
  };
  let failure, providerEvidence;
  try {
    await p.goto('http://127.0.0.1:5199/uygulama/borsa-baglantilari');
    await p.getByText('Yeni bir Binance test hesabı bağla', { exact: true }).click();
    await p.getByLabel('Testnet API anahtarı', { exact: true }).waitFor();
    const success = 'Binance testnet hesabı doğrulandı ve güvenli biçimde bağlandı.';
    await submit('synthetic-withdraw-true', 'Spot', success, true);
    const trueEvidence = await evidence();
    check('true-account-flag-recorded-without-claiming-withdrawal-disabled', trueEvidence.capabilities.includes('ACCOUNT_WITHDRAW_FLAG_TRUE') && !trueEvidence.capabilities.includes('ACCOUNT_WITHDRAW_DISABLED'));
    check('spot-testnet-external-transfers-explicitly-unsupported', trueEvidence.capabilities.includes('TESTNET_EXTERNAL_TRANSFERS_UNSUPPORTED'));
    check('connected-account-marked-healthy', await p.locator('.connection-title span').getAttribute('data-healthy') === 'true');
    await p.screenshot({ path: output + '/spot-true-connected-desktop.png', fullPage: true });
    await p.setViewportSize({ width: 390, height: 844 });
    check('mobile-no-horizontal-overflow', await p.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
    check('mobile-connected-account-visible', await p.locator('.connection-list').getByText('Synthetic synthetic-withdraw-true', { exact: true }).isVisible());
    await p.screenshot({ path: output + '/spot-true-connected-mobile.png', fullPage: true });
    await p.setViewportSize({ width: 1440, height: 1000 });
    await submit('synthetic-withdraw-false', 'Spot', success, true);
    check('false-account-flag-still-recorded', (await evidence()).capabilities.includes('ACCOUNT_WITHDRAW_DISABLED'));
    await submit('synthetic-no-trade', 'Spot', 'Testnet hesabı işlem yapılabilir durumda değil.', false);
    for (const key of ['synthetic-missing', 'synthetic-null', 'synthetic-string'])
      await submit(key, 'Spot', 'Testnet hesabının işlem ve para çekme/transfer durumu doğrulanamadı.', false);
    await submit('synthetic-rejected', 'Spot', 'Testnet hesabı doğrulanamadı.', false);
    check('provider-body-never-disclosed', !(await p.locator('body').innerText()).includes('synthetic-private-provider-body'));
    await submit('synthetic-withdraw-true', 'Perpetual', 'Vadeli testnet hesabı dışarı transfer için açık görünüyor.', false);
    await p.screenshot({ path: output + '/futures-still-rejected.png', fullPage: true });
    await submit('synthetic-withdraw-false', 'Perpetual', success, true);
    providerEvidence = await evidence();
    check('futures-one-way-gate-preserved', providerEvidence.capabilities.includes('ONE_WAY_MODE') && providerEvidence.capabilities.includes('ACCOUNT_TRANSFER_OUT_DISABLED'));
    check('only-fixed-testnet-read-endpoints-used', providerEvidence.requests.length === 19 && providerEvidence.requests.every(r => /^GET (testnet\.binance\.vision\/api\/v3\/(time|account)|testnet\.binancefuture\.com\/fapi\/v1\/(time|accountConfig|positionSide\/dual))$/.test(r)));
    check('no-browser-errors', errors.length === 0);
  } catch (error) {
    failure = error.message;
    await p.screenshot({ path: output + '/failure.png', fullPage: true }).catch(() => {});
  } finally { await context.close(); }
  return { passed: !failure, checks, errors, failure, providerEvidence,
    boundary: 'Production form and credential validator with synthetic identity/HTTP and in-memory connection summaries. No real subscription/2FA/SQL/Binance/order or key permission verification.' };
}
