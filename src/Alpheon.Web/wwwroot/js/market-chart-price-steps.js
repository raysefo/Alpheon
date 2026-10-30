// PRICE_FILTER.tickSize is supplied by the recording; precision alone is not a tick.
export function configurePriceSteps(select, value = .01) {
    const tick = Number(value);
    const base = Number.isFinite(tick) && tick >= 1e-8 && tick <= 1000 ? tick : .01;
    const digits = base.toFixed(8).replace(/0+$/, '').split('.')[1]?.length || 0;
    if (select.dataset.tick !== String(base)) {
        select.replaceChildren();
        for (const factor of [1, 5, 10, 50]) {
            const option = document.createElement('option'), step = Number((base * factor).toFixed(8));
            option.value = String(step); option.textContent = step.toLocaleString('tr-TR', { minimumFractionDigits: Math.max(2, digits), maximumFractionDigits: Math.max(2, digits) });
            select.append(option);
        }
        select.dataset.tick = String(base);
    }
    return Math.max(2, digits);
}
