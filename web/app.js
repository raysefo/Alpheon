(() => {
  "use strict";

  const routes = {
    "/uygulama": ["dashboard", "Kontrol merkezi"],
    "/uygulama/baslangic": ["onboarding", "Hızlı başlangıç"],
    "/uygulama/strateji": ["strategy", "Strateji laboratuvarı"],
    "/uygulama/islemler": ["trades", "İşlemler"],
    "/uygulama/raporlar": ["reports", "Raporlar"],
    "/uygulama/bildirimler": ["notifications", "Bildirimler"],
    "/uygulama/abonelik": ["subscription", "Abonelik"],
    "/uygulama/ayarlar": ["settings", "Ayarlar"],
  };
  const [activeRoute, activeTitle] = routes[window.location.pathname] || routes["/uygulama"];
  document.querySelector(`[data-view="${activeRoute}"]`)?.setAttribute("data-active", "true");
  document.querySelector("[data-page-title]").textContent = activeTitle;
  document.querySelectorAll(`[data-route="${activeRoute}"]`).forEach((link) => link.dataset.active = "true");

  const dateFormatter = new Intl.DateTimeFormat("tr-TR", { day: "2-digit", month: "2-digit", year: "numeric" });
  const dateTimeFormatter = new Intl.DateTimeFormat("tr-TR", { day: "2-digit", month: "2-digit", year: "numeric", hour: "2-digit", minute: "2-digit" });
  document.querySelector("[data-date]").textContent = dateFormatter.format(new Date());

  const escapeHtml = (value) => String(value ?? "—").replace(/[&<>"']/g, (char) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[char]);
  const number = (value, digits = 2) => new Intl.NumberFormat("tr-TR", { minimumFractionDigits: digits, maximumFractionDigits: digits }).format(Number(value || 0));
  const percent = (value) => `%${number(Number(value || 0) * 100, 2)}`;
  const formatDate = (value, withTime = true) => {
    if (!value) return "—";
    const date = new Date(value);
    return Number.isNaN(date.getTime()) ? "—" : (withTime ? dateTimeFormatter : dateFormatter).format(date);
  };
  const api = async (path) => {
    const response = await fetch(path, { cache: "no-store" });
    if (!response.ok) throw new Error(`Veri servisi ${response.status} yanıtı verdi.`);
    return response.json();
  };
  const empty = (title, copy) => `<div class="empty-state"><div><strong>${escapeHtml(title)}</strong>${escapeHtml(copy)}</div></div>`;
  const table = (rows, columns) => {
    if (!rows?.length) return empty("Henüz kayıt yok.", "Bot yeni veri ürettiğinde burada görünecek.");
    return `<table class="data-table"><thead><tr>${columns.map(([label]) => `<th>${escapeHtml(label)}</th>`).join("")}</tr></thead><tbody>${rows.map((row) => `<tr>${columns.map(([, render]) => `<td>${render(row)}</td>`).join("")}</tr>`).join("")}</tbody></table>`;
  };

  let tradeRows = [];
  let comparisonData = null;

  function renderChart(trades) {
    const target = document.querySelector("[data-equity-chart]");
    if (!target) return;
    const ordered = [...(trades || [])].reverse();
    if (!ordered.length) {
      target.innerHTML = '<div class="chart-placeholder">İlk kapanmış işlemden sonra equity eğrisi oluşacak.</div>';
      return;
    }
    let equity = 1000;
    const points = [{ value: equity }];
    ordered.forEach((trade) => { equity += Number(trade.net_pnl || 0); points.push({ value: equity }); });
    const min = Math.min(...points.map((item) => item.value));
    const max = Math.max(...points.map((item) => item.value));
    const span = Math.max(1, max - min);
    const coordinates = points.map((item, index) => {
      const x = 20 + (index / Math.max(1, points.length - 1)) * 760;
      const y = 235 - ((item.value - min) / span) * 190;
      return `${x.toFixed(1)},${y.toFixed(1)}`;
    });
    const line = coordinates.join(" ");
    const area = `20,255 ${line} 780,255`;
    target.innerHTML = `<svg viewBox="0 0 800 270" preserveAspectRatio="none" role="img" aria-label="Paper equity eğrisi"><defs><linearGradient id="equity-fill" x1="0" y1="0" x2="0" y2="1"><stop stop-color="oklch(0.765 0.14 165)" stop-opacity=".25"/><stop offset="1" stop-color="oklch(0.765 0.14 165)" stop-opacity="0"/></linearGradient></defs><g stroke="oklch(1 0 0/.06)"><path d="M20 45H780M20 95H780M20 145H780M20 195H780M20 245H780"/></g><polygon points="${area}" fill="url(#equity-fill)"/><polyline points="${line}" fill="none" stroke="oklch(0.84 0.105 165)" stroke-width="2.5" vector-effect="non-scaling-stroke" stroke-linecap="round" stroke-linejoin="round"/></svg>`;
  }

  function renderTrades(rows) {
    const target = document.querySelector("[data-trades]");
    if (!target) return;
    const query = (document.querySelector("[data-trade-search]")?.value || "").trim().toLocaleUpperCase("tr-TR");
    const direction = document.querySelector("[data-trade-direction]")?.value || "";
    const filtered = rows.filter((row) => (!query || `${row.symbol} ${row.action} ${row.reason}`.toLocaleUpperCase("tr-TR").includes(query)) && (!direction || row.direction === direction));
    target.innerHTML = table(filtered, [
      ["Tarih", (row) => `<span class="tabular">${formatDate(row.timestamp)}</span>`],
      ["Coin", (row) => `<strong>${escapeHtml(row.symbol)}</strong>`],
      ["İşlem", (row) => escapeHtml(row.action)],
      ["Yön", (row) => `<span class="badge ${row.direction === "LONG" ? "badge--good" : ""}">${escapeHtml(row.direction)}</span>`],
      ["Fiyat", (row) => `<span class="tabular">${number(row.price, 5)}</span>`],
      ["Net", (row) => `<span class="tabular ${Number(row.net_pnl) >= 0 ? "positive" : "negative"}">${number(row.net_pnl)} USDT</span>`],
      ["Neden", (row) => escapeHtml(row.reason)],
    ]);
  }

  function renderStrategy(data) {
    comparisonData = data;
    const target = document.querySelector("[data-strategy-compare]");
    const status = document.querySelector("[data-strategy-status]");
    const gates = document.querySelector("[data-gates]");
    if (!target) return;
    if (!data?.available || !data.profiles) {
      target.innerHTML = empty("Karşılaştırma henüz tamamlanmadı.", data?.status || "Aynı veri kesimindeki çalışma bekleniyor.");
      if (gates) gates.innerHTML = empty("Kapı sonucu yok.", "Karşılaştırma tamamlandığında otomatik oluşacak.");
      return;
    }
    const candidate = data.profiles.candidate_v2_1h_4h;
    const control = data.profiles.control_4h;
    const accepted = Boolean(data.accepted_for_robustness_suite);
    status.textContent = accepted ? "Sağlamlık suite’ine geçebilir" : "Temel kapılarda red";
    status.className = `badge ${accepted ? "badge--good" : "badge--bad"}`;
    document.querySelector("[data-comparison-date]").textContent = `Veri bitişi ${formatDate(data.data_end)} · ${data.days} gün`;
    const profile = (title, subtitle, report) => `<article class="strategy-column"><div class="strategy-column__top"><div><p class="eyebrow">${escapeHtml(subtitle)}</p><h3>${escapeHtml(title)}</h3></div><span class="badge ${Number(report.portfolio_net_pnl) > 0 ? "badge--good" : "badge--bad"}">${Number(report.portfolio_net_pnl) > 0 ? "Pozitif" : "Negatif"}</span></div><div class="strategy-metrics"><div><span>Kapanmış işlem</span><strong>${number(report.trades, 0)}</strong></div><div><span>Net PnL</span><strong class="${Number(report.portfolio_net_pnl) >= 0 ? "positive" : "negative"}">${number(report.portfolio_net_pnl)} USDT</strong></div><div><span>Profit factor</span><strong>${report.profit_factor == null ? "—" : number(report.profit_factor)}</strong></div><div><span>Maks. drawdown</span><strong>${percent(report.max_drawdown)}</strong></div><div><span>Beklenti</span><strong>${number(report.expectancy)}</strong></div><div><span>İşlem başı risk</span><strong>${percent(report.config?.risk_per_trade)}</strong></div></div></article>`;
    target.innerHTML = profile("1H tetik + 4H rejim", "Yeniden tasarlanan aday", candidate) + profile("4H tek zaman", "Kontrol grubu", control);
    const labels = {
      minimum_150_trades: "En az 150 kapanmış işlem", positive_net_pnl: "Net PnL pozitif", positive_expectancy: "Beklenti pozitif",
      profit_factor_at_least_1_20: "Profit factor en az 1,20", max_drawdown_at_most_10_percent: "Maksimum drawdown en fazla %10",
      accounting_error_at_most_0_01: "Muhasebe farkı en fazla 0,01", zero_risk_violations: "Risk ihlali yok",
      symbol_contribution_at_most_50_percent: "Tek coin katkısı en fazla %50", more_trades_than_4h_control: "4H kontrolden fazla işlem",
      risk_adjusted_result_at_least_90_percent_of_control: "Risk-düzeltilmiş sonuç kontrolün en az %90’ı",
    };
    gates.innerHTML = Object.entries(data.comparison_checks || {}).map(([key, passed]) => `<div class="gate-row"><span>${escapeHtml(labels[key] || key)}</span><span class="gate-icon" data-pass="${Boolean(passed)}" title="${passed ? "Geçti" : "Kaldı"}"></span></div>`).join("");
  }

  function renderReadiness(data) {
    const target = document.querySelector("[data-readiness]");
    if (!target) return;
    const items = [
      ["Gerçek zamanlı paper", `${data.paper?.calendar_days || 0}/90 gün · ${data.paper?.closed_trades || 0}/30 işlem`, data.paper?.passed],
      ["Binance testnet", "En az 14 gün · henüz uygulanmadı", data.testnet?.passed],
      ["1× mikro pilot", "Ayrı kullanıcı onayı gerekir", data.live?.passed],
    ];
    target.innerHTML = items.map(([title, copy, passed]) => `<div class="timeline-item"><span class="timeline-dot" style="box-shadow:0 0 0 1px oklch(1 0 0/.16),inset 0 0 0 .25rem ${passed ? "var(--success)" : "var(--danger)"}"></span><div><h3>${title}</h3><p>${copy}</p></div></div>`).join("");
  }

  async function load() {
    const healthLabel = document.querySelector("[data-health-label]");
    try {
      const [status, universe, signals, positions, trades, performance, comparison, readiness] = await Promise.all([
        api("/api/status"), api("/api/universe"), api("/api/signals?limit=120"), api("/api/positions"), api("/api/trades?limit=250"),
        api("/api/performance"), api("/api/strategy-comparison"), api("/api/readiness"),
      ]);
      const heartbeat = status.heartbeat || {};
      const wallet = status.wallet || {};
      const age = Number(heartbeat.age_seconds ?? Infinity);
      const healthy = heartbeat.status === "HEALTHY" && age < 600;
      healthLabel.textContent = healthy ? "Bot sağlıklı" : heartbeat.status || "Bot çalışmıyor";
      document.querySelector("[data-health-dot]").style.background = healthy ? "var(--success)" : "var(--danger)";
      const metrics = document.querySelector("[data-metrics]");
      if (metrics) metrics.innerHTML = [
        ["Bot durumu", heartbeat.status || "Kayıt yok", healthy ? "positive" : "negative", heartbeat.updated_at ? `Son heartbeat ${formatDate(heartbeat.updated_at)}` : "Yeni sürümle başlatılmadı"],
        ["Equity", `${number(wallet.equity || wallet.cash || 1000)} USDT`, "", `Başlangıç ${number(wallet.initial_capital || 1000)} USDT`],
        ["Net PnL", `${number(performance.net_pnl)} USDT`, Number(performance.net_pnl) >= 0 ? "positive" : "negative", `${number(performance.trades, 0)} ledger olayı`],
        ["Drawdown", percent(wallet.drawdown), Number(wallet.drawdown) > 0.1 ? "negative" : "warning", "Sınır %10,00"],
      ].map(([label, value, tone, detail]) => `<div class="metric-cell"><div class="metric-label">${label}</div><div class="metric-value tabular ${tone}">${escapeHtml(value)}</div><div class="metric-delta">${escapeHtml(detail)}</div></div>`).join("");
      document.querySelector("[data-universe]").innerHTML = (universe.symbols || []).map((symbol) => `<span class="coin">${escapeHtml(symbol.replace("USDT", "/USDT"))}</span>`).join("") || '<span class="quiet">Evren snapshotı yok.</span>';
      const counts = {};
      signals.forEach((signal) => (signal.reasons?.length ? signal.reasons : ["GEÇTİ"]).forEach((reason) => counts[reason] = (counts[reason] || 0) + 1));
      const maximum = Math.max(1, ...Object.values(counts));
      document.querySelector("[data-funnel]").innerHTML = Object.entries(counts).sort((a, b) => b[1] - a[1]).slice(0, 7).map(([reason, count]) => `<div class="funnel-row"><span class="funnel-row__label" title="${escapeHtml(reason)}">${escapeHtml(reason.replaceAll("_", " "))}</span><span class="funnel-row__bar"><span style="width:${Math.max(4, count / maximum * 100)}%"></span></span><span class="funnel-row__value">${count}</span></div>`).join("") || '<span class="quiet">Sinyal değerlendirmesi yok.</span>';
      document.querySelector("[data-positions]").innerHTML = table(positions, [["Coin", (row) => `<strong>${escapeHtml(row.symbol)}</strong>`], ["Yön", (row) => `<span class="badge">${escapeHtml(row.direction)}</span>`], ["Giriş", (row) => `<span class="tabular">${number(row.entry_price, 5)}</span>`], ["Stop", (row) => `<span class="tabular">${number(row.current_stop, 5)}</span>`], ["Miktar", (row) => `<span class="tabular">${number(row.remaining_qty, 5)}</span>`], ["Tarih", (row) => `<span class="tabular">${formatDate(row.entry_time)}</span>`]]);
      tradeRows = trades;
      renderTrades(tradeRows);
      renderChart(tradeRows.filter((row) => row.action === "CLOSE"));
      renderStrategy(comparison);
      renderReadiness(readiness);
      document.querySelector("[data-report-created]").textContent = comparison.available ? `Üretim ${formatDate(comparison.generated_at)}` : "Henüz oluşturulmadı";
      const reportSummary = document.querySelector("[data-report-summary]");
      if (reportSummary) reportSummary.innerHTML = comparison.available ? `<div class="settings-row"><div><h3>${escapeHtml(comparison.run_id)}</h3><p>${comparison.days} gün · bitiş ${formatDate(comparison.data_end)}</p></div><span class="badge ${comparison.accepted_for_robustness_suite ? "badge--good" : "badge--bad"}">${comparison.accepted_for_robustness_suite ? "Temel kapılar geçti" : "Temel kapılarda red"}</span></div>` : empty("Rapor yok.", "Strateji karşılaştırması tamamlandığında burada görünecek.");
    } catch (error) {
      healthLabel.textContent = "Veri okunamadı";
      document.querySelector("[data-health-dot]").style.background = "var(--danger)";
      document.querySelectorAll(".skeleton").forEach((item) => item.replaceWith(Object.assign(document.createElement("div"), { className: "negative", textContent: error.message })));
    }
  }

  document.querySelectorAll("[data-refresh]").forEach((button) => button.addEventListener("click", load));
  document.querySelector("[data-trade-search]")?.addEventListener("input", () => renderTrades(tradeRows));
  document.querySelector("[data-trade-direction]")?.addEventListener("change", () => renderTrades(tradeRows));
  document.querySelectorAll(".toggle").forEach((toggle) => toggle.addEventListener("click", () => toggle.setAttribute("aria-pressed", String(toggle.getAttribute("aria-pressed") !== "true"))));
  document.querySelectorAll("[data-choice]").forEach((choice) => choice.addEventListener("click", () => {
    choice.parentElement.querySelectorAll("[data-choice]").forEach((item) => item.setAttribute("aria-pressed", String(item === choice)));
  }));
  let onboardingStep = 1;
  const showOnboardingStep = (step) => {
    onboardingStep = Math.min(3, Math.max(1, step));
    document.querySelectorAll("[data-onboarding-step]").forEach((panel) => panel.toggleAttribute("hidden", Number(panel.dataset.onboardingStep) !== onboardingStep));
    const progress = document.querySelector("[data-onboarding-progress]");
    if (progress) progress.textContent = `${onboardingStep} / 3`;
  };
  document.querySelectorAll("[data-onboarding-next]").forEach((button) => button.addEventListener("click", () => showOnboardingStep(onboardingStep + 1)));
  document.querySelectorAll("[data-onboarding-back]").forEach((button) => button.addEventListener("click", () => showOnboardingStep(onboardingStep - 1)));
  document.querySelector("[data-export]")?.addEventListener("click", () => {
    if (!tradeRows.length) return;
    const fields = ["timestamp", "symbol", "action", "direction", "price", "qty", "net_pnl", "fees", "funding", "reason"];
    const csv = [fields.join(";"), ...tradeRows.map((row) => fields.map((field) => `"${String(row[field] ?? "").replaceAll('"', '""')}"`).join(";"))].join("\n");
    const link = document.createElement("a");
    link.href = URL.createObjectURL(new Blob(["\ufeff", csv], { type: "text/csv;charset=utf-8" }));
    link.download = `alpheon-islemler-${new Date().toISOString().slice(0, 10)}.csv`;
    link.click();
    URL.revokeObjectURL(link.href);
  });
  load();
  window.setInterval(load, 30000);
})();
