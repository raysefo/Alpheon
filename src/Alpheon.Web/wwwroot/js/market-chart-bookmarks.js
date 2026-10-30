import { dateTime } from './date-format.js';

// Notes are authenticated recording metadata. Nothing is written to browser storage.
export function createBookmarks(root, context, invoke, jump, pauseReplay) {
    const abort = new AbortController(), host = document.createElement('section');
    host.className = 'market-bookmarks'; host.setAttribute('aria-label', 'Replay yer imleri'); host.hidden = true;
    host.innerHTML = `<div class="bookmark-heading"><h3>Replay yer imleri <span data-bookmark-count></span></h3><button type="button" data-bookmark-refresh>Listeyi yenile</button></div>
      <p class="market-hint" data-bookmark-selection></p><button type="button" data-bookmark-add>Bu ana yer imi ekle</button>
      <p class="market-hint" data-bookmark-notice role="status" hidden></p><div data-bookmark-list></div>`;
    root.querySelector('.market-replay').after(host);
    const dialog = document.createElement('dialog'); dialog.className = 'market-bookmark-dialog';
    dialog.innerHTML = `<form><div class="bookmark-heading"><h3>Yer imi ekle</h3><button type="button" data-bookmark-close aria-label="Yer imi penceresini kapat">Kapat</button></div>
      <p data-bookmark-description></p><p data-bookmark-time class="market-hint"></p>
      <label data-bookmark-title-label>Yer imi adı<input data-bookmark-title maxlength="80" required autocomplete="off"></label>
      <label data-bookmark-note-label>Not<textarea data-bookmark-note maxlength="1000" rows="4"></textarea></label>
      <p class="market-hint" data-bookmark-counter></p><p data-bookmark-error role="alert" hidden></p><p data-bookmark-stale role="status" hidden></p>
      <div class="bookmark-actions"><button type="button" data-bookmark-cancel>Vazgeç</button><button type="submit" data-bookmark-save>Yer imini kaydet</button></div></form>`;
    const heading = dialog.querySelector('h3'); heading.id = 'bookmark-' + crypto.randomUUID(); dialog.setAttribute('aria-labelledby', heading.id); root.append(dialog);
    const find = selector => dialog.querySelector(selector), list = host.querySelector('[data-bookmark-list]'), add = host.querySelector('[data-bookmark-add]'), refresh = host.querySelector('[data-bookmark-refresh]');
    const title = find('[data-bookmark-title]'), note = find('[data-bookmark-note]');
    let identity = '', inputSettings, state = null, signature = '', draft = null, busy = false, disposed = false, returnFocus;
    const c = () => context(), settings = () => c().settings || {}, ready = () => settings().enabled === true && settings().ready === true;
    const items = () => Array.isArray(state?.items) ? state.items : [];
    const selected = () => { const time = c().selected; return Number.isSafeInteger(time) && c().sourceTimes.indexOf(time) >= 2 ? time : null; };
    const stamp = time => dateTime(time * 1000, true);
    function notice(text) { const node = host.querySelector('[data-bookmark-notice]'); node.textContent = text; node.hidden = !text; }
    function error(text) { find('[data-bookmark-error]').textContent = text; find('[data-bookmark-error]').hidden = !text; }
    function controls() {
        add.disabled = busy || !ready() || !state || selected() === null;
        refresh.disabled = busy || !ready();
        for (const button of list.querySelectorAll('button')) button.disabled = busy || !ready();
        dialog.dataset.busy = String(busy);
        title.disabled = note.disabled = busy || draft?.mode === 'delete';
        for (const button of dialog.querySelectorAll('[data-bookmark-close],[data-bookmark-cancel]')) button.disabled = busy;
        const blocked = draft?.stale || draft?.uncertain;
        find('[data-bookmark-save]').disabled = busy || !ready() || !!blocked;
        find('[data-bookmark-save]').textContent = busy ? 'İşleniyor…' : draft?.mode === 'delete' ? 'Evet, yer imini sil' : 'Yer imini kaydet';
        find('[data-bookmark-stale]').hidden = !blocked;
        find('[data-bookmark-stale]').textContent = draft?.uncertain ? 'İşlem sonucu doğrulanamadı. Taslağınız korunuyor; kapatıp listeyi yenileyin.' : draft?.stale ? 'Oturum veya yer imi değişti. Taslağınız korunuyor; kapatıp listeyi yenileyin.' : '';
        find('[data-bookmark-counter]').textContent = `${note.value.length} / 1.000 karakter`;
    }
    function render() {
        if (disposed) return;
        const nextSignature = `${identity}\0${ready()}\0${state?.revision ?? ''}\0${items().length}`;
        host.querySelector('[data-bookmark-count]').textContent = `${items().length} / 50`;
        const time = selected();
        host.querySelector('[data-bookmark-selection]').textContent = !ready() ? 'Yer imi için kaydı durdurup kayıtlı oturumu açın.' : time === null ? 'Replay’i açıp bir kaynak mumu seçin. Mavi noktalar kayıtlı yer imlerini gösterir.' : `Seçili kaynak mumu: ${stamp(time)} · Mavi noktalar yer imleri.`;
        if (signature !== nextSignature) {
            signature = nextSignature; list.replaceChildren();
            if (!items().length) { const empty = document.createElement('p'); empty.className = 'market-hint'; empty.textContent = state ? 'Bu oturumda henüz yer imi yok.' : 'Yer imi listesini yenileyerek başlayın.'; list.append(empty); }
            for (const item of items()) {
                const row = document.createElement('article'); row.className = 'bookmark-row'; row.dataset.bookmarkId = item.id; row.dataset.bookmarkTime = String(item.time);
                const label = document.createElement('strong'); label.textContent = item.title;
                const timeLabel = document.createElement('time'); timeLabel.dateTime = new Date(item.time * 1000).toISOString(); timeLabel.textContent = stamp(item.time);
                row.append(label, timeLabel);
                if (item.note) { const content = document.createElement('p'); content.className = 'bookmark-note'; content.textContent = item.note; row.append(content); }
                const actions = document.createElement('div'); actions.className = 'bookmark-actions';
                for (const [action, text] of [['go', 'Bu ana git'], ['edit', 'Düzenle'], ['delete', 'Sil']]) { const button = document.createElement('button'); button.type = 'button'; button.dataset.bookmarkAction = action; button.textContent = text; actions.append(button); }
                row.append(actions); list.append(row);
            }
        }
        for (const row of list.querySelectorAll('[data-bookmark-time]')) row.setAttribute('aria-current', Number(row.dataset.bookmarkTime) === time ? 'time' : 'false');
        controls();
    }
    function accept(next) {
        if (!next || next.recordingId !== settings().recordingId || !Array.isArray(next.items)) return false;
        state = next; render(); return true;
    }
    function close() { if (dialog.open) dialog.close(); }
    async function load() {
        if (disposed || busy || !ready()) return false;
        const before = identity, ctx = c(); busy = true; controls();
        try {
            const result = await invoke('ReloadChartBookmarks', ctx.scope, ctx.symbol);
            if (disposed || identity !== before) return false;
            if (result.succeeded && accept(result.state)) { notice('Yer imleri yenilendi.'); return true; }
            notice(result.message || 'Yer imleri yüklenemedi.'); return false;
        } catch { if (!disposed && before === identity) notice('Yer imleri alınamadı. Bağlantıyı kontrol edip listeyi yenileyin.'); return false; }
        finally { busy = false; if (!disposed) render(); }
    }
    function open(item, mode = 'edit') {
        if (disposed || busy || !ready() || !state || dialog.open) return;
        const time = item?.time ?? selected(); if (time === null) return;
        pauseReplay();
        const ctx = c(); returnFocus = document.activeElement;
        draft = { id: item?.id ?? null, time, mode, scope: ctx.scope, symbol: ctx.symbol, revision: state.revision, stale: false, uncertain: false };
        heading.textContent = mode === 'delete' ? 'Yer imini sil' : item ? 'Yer imini düzenle' : 'Yer imi ekle';
        find('[data-bookmark-description]').textContent = mode === 'delete' ? `“${item.title}” yer imi ve notu kaldırılsın mı? Piyasa kaydı korunur.` : 'Ad ve not bu oturumla birlikte saklanır. Zaman, seçili 5 saniyelik kaynak mumudur.';
        find('[data-bookmark-time]').textContent = `${ctx.symbol} · ${stamp(time)}`;
        title.value = item?.title ?? 'Önemli an'; note.value = item?.note ?? '';
        for (const selector of ['[data-bookmark-title-label]', '[data-bookmark-note-label]', '[data-bookmark-counter]']) find(selector).hidden = mode === 'delete';
        dialog.dataset.mode = mode; error(''); controls(); dialog.showModal();
        if (mode === 'delete') find('[data-bookmark-cancel]').focus(); else { title.focus(); title.select(); }
    }
    add.addEventListener('click', () => { const item = items().find(x => x.time === selected()); open(item); }, { signal: abort.signal });
    refresh.addEventListener('click', load, { signal: abort.signal });
    host.addEventListener('click', event => {
        const button = event.target.closest('[data-bookmark-action]'); if (!button || busy || !ready()) return;
        const item = items().find(x => x.id === button.closest('[data-bookmark-id]')?.dataset.bookmarkId); if (!item) return;
        if (button.dataset.bookmarkAction === 'go') { if (jump(item.time)) { notice(`Yer imine dönüldü: ${stamp(item.time)}`); render(); } else notice('Bu an güncel kayıtta bulunamadı. Kaydı yeniden açın.'); }
        else open(item, button.dataset.bookmarkAction);
    }, { signal: abort.signal });
    dialog.addEventListener('keydown', event => {
        event.stopPropagation();
        if (event.key !== 'Tab') return;
        const controls = [...dialog.querySelectorAll('button:not(:disabled),input:not(:disabled),textarea:not(:disabled)')].filter(x => x.getClientRects().length);
        const first = controls[0], last = controls.at(-1);
        if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last?.focus(); }
        else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first?.focus(); }
    }, { signal: abort.signal });
    dialog.addEventListener('cancel', event => { if (busy) event.preventDefault(); }, { signal: abort.signal });
    dialog.addEventListener('close', () => {
        draft = null;
        if (returnFocus?.isConnected && !returnFocus.disabled && !returnFocus.inert) returnFocus.focus({ preventScroll: true });
        else if (add.isConnected && !add.disabled) add.focus({ preventScroll: true });
        returnFocus = null; render();
    }, { signal: abort.signal });
    dialog.addEventListener('click', event => { if (!busy && event.target.closest('[data-bookmark-close],[data-bookmark-cancel]')) close(); }, { signal: abort.signal });
    note.addEventListener('input', controls, { signal: abort.signal });
    dialog.querySelector('form').addEventListener('submit', async event => {
        event.preventDefault(); if (!draft || busy || draft.stale || draft.uncertain || !ready()) return;
        const active = draft; busy = true; error(''); controls();
        try {
            const result = active.mode === 'delete'
                ? await invoke('DeleteChartBookmark', active.scope, active.symbol, active.id, active.revision)
                : await invoke('SaveChartBookmark', active.scope, active.symbol, active.id, active.time, title.value.trim(), note.value, active.revision);
            if (disposed || draft !== active) return;
            if (result.succeeded && accept(result.state)) { close(); notice(result.message); }
            else { active.stale = result.stale === true; active.uncertain = result.unknownOutcome === true || result.succeeded === true; error(result.message || 'Yer imi işlemi tamamlanamadı.'); }
        } catch {
            if (!disposed && draft === active) { active.uncertain = true; error('İşlem sonucu doğrulanamadı. Kapatıp listeyi yenilemeden tekrar kaydetmeyin.'); }
        } finally { busy = false; if (!disposed) render(); }
    }, { signal: abort.signal });
    return {
        update() {
            if (disposed) return;
            const ctx = c(), cfg = settings(), next = `${ctx.scope ?? ''}\0${ctx.symbol ?? ''}\0${cfg.recordingId ?? ''}`;
            if (identity !== next) { identity = next; state = null; inputSettings = null; signature = ''; notice(''); close(); }
            host.hidden = cfg.enabled !== true;
            if (cfg !== inputSettings) {
                inputSettings = cfg;
                if (cfg.loaded === true) accept({ recordingId: cfg.recordingId, revision: cfg.revision, items: cfg.items || [] });
                if (draft && (!ready() || draft.revision !== state?.revision)) draft.stale = true;
            }
            render();
        },
        dispose() { if (disposed) return; disposed = true; abort.abort(); close(); dialog.remove(); host.remove(); }
    };
}
