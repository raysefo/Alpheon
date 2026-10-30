(() => {
  "use strict";

  window.alpheonPrintUncertainty = () => {
    const report = document.querySelector(".uncertainty-result");
    if (!report) return;
    const details = report.querySelector("details");
    const wasOpen = details?.open;
    if (details) details.open = true;
    document.body.classList.add("alpheon-uncertainty-print");
    const cleanup = () => {
      document.body.classList.remove("alpheon-uncertainty-print");
      if (details) details.open = wasOpen;
    };
    window.addEventListener("afterprint", cleanup, { once: true });
    try { window.print(); } catch (error) { cleanup(); throw error; }
  };

  const menu = document.querySelector("[data-mobile-menu]");
  const openButton = document.querySelector("[data-menu-button]");
  const closeButton = document.querySelector("[data-menu-close]");
  const desktopMenu = window.matchMedia("(min-width: 64rem)");
  const setMenu = (open, returnFocus = false) => {
    if (!menu || !openButton) return;
    menu.dataset.open = String(open);
    menu.setAttribute("aria-hidden", String(!open));
    menu.inert = !open;
    openButton.setAttribute("aria-expanded", String(open));
    if (open) closeButton?.focus();
    else if (returnFocus) openButton.focus();
  };
  openButton?.addEventListener("click", () => setMenu(true));
  closeButton?.addEventListener("click", () => setMenu(false, true));
  menu?.querySelectorAll("a").forEach((link) => link.addEventListener("click", () => setMenu(false)));
  document.addEventListener("keydown", (event) => {
    if (event.key === "Escape" && menu?.dataset.open === "true") setMenu(false, true);
  });
  desktopMenu.addEventListener("change", (event) => {
    if (event.matches) setMenu(false);
  });

  document.addEventListener("click", (event) => {
    if (!(event.target instanceof Element)) return;
    const button = event.target.closest("[data-password-toggle]");
    if (!button) return;
    const input = document.getElementById(button.getAttribute("aria-controls"));
    if (!input) return;
    const currentValue = input.value;
    const selectionStart = input.selectionStart;
    const selectionEnd = input.selectionEnd;
    const visible = input.type === "password";
    input.type = visible ? "text" : "password";
    input.value = currentValue;
    if (selectionStart !== null && selectionEnd !== null) {
      input.setSelectionRange(selectionStart, selectionEnd);
    }
    button.dataset.visible = String(visible);
    const label = visible ? "Şifreyi gizle" : "Şifreyi göster";
    button.setAttribute("aria-label", label);
    button.setAttribute("title", label);
    input.focus({ preventScroll: true });
  });

  document.addEventListener("submit", (event) => {
    if (!(event.target instanceof Element)) return;
    const form = event.target.closest("[data-account-auth-form]");
    if (!form) return;
    const button = form.querySelector("[data-auth-submit-button]");
    if (!button || button.disabled) return;
    button.setAttribute("aria-busy", "true");
    button.classList.add("is-loading");
    const label = button.querySelector("[data-auth-submit-label]");
    if (label) label.textContent = "İşleminiz yapılıyor…";
    window.setTimeout(() => { button.disabled = true; }, 0);
  });

  const hero = document.querySelector("[data-hero]");
  hero?.addEventListener("pointermove", (event) => {
    const bounds = hero.getBoundingClientRect();
    hero.style.setProperty("--mx", `${((event.clientX - bounds.left) / bounds.width) * 100}%`);
    hero.style.setProperty("--my", `${((event.clientY - bounds.top) / bounds.height) * 100}%`);
  }, { passive: true });

  const reduced = window.matchMedia("(prefers-reduced-motion: reduce)").matches;
  const revealItems = document.querySelectorAll(".reveal");
  if (reduced || !("IntersectionObserver" in window)) {
    revealItems.forEach((item) => item.classList.add("is-visible"));
  } else {
    const observer = new IntersectionObserver((entries) => {
      entries.forEach((entry) => {
        if (!entry.isIntersecting) return;
        entry.target.animate(
          [
            { opacity: 0, transform: "translateY(18px)", filter: "blur(4px)" },
            { opacity: 1, transform: "translateY(0)", filter: "blur(0)" },
          ],
          { duration: 520, easing: "cubic-bezier(.2,0,0,1)", fill: "both" },
        );
        observer.unobserve(entry.target);
      });
    }, { threshold: 0.14 });
    revealItems.forEach((item) => observer.observe(item));
  }

  const authRoot = document.querySelector("[data-auth]");
  if (authRoot) {
    const registerMode = window.location.pathname === "/kayit";
    authRoot.querySelector("[data-auth-title]").textContent = registerMode ? "Hesabını oluştur." : "Tekrar hoş geldin.";
    authRoot.querySelector("[data-auth-copy]").textContent = registerMode
      ? "Paper çalışma alanını birkaç dakika içinde hazırla."
      : "Stratejilerine ve çalışma alanına devam et.";
    authRoot.querySelector("[data-name-field]")?.toggleAttribute("hidden", !registerMode);
    authRoot.querySelector("[data-auth-submit]").textContent = registerMode ? "Ücretsiz hesap oluştur" : "Giriş yap";
    const switchText = authRoot.querySelector("[data-auth-switch]");
    if (switchText) switchText.innerHTML = registerMode
      ? 'Zaten hesabın var mı? <a href="/giris">Giriş yap</a>'
      : 'Henüz hesabın yok mu? <a href="/kayit">Ücretsiz hesap oluştur</a>';

    const form = authRoot.querySelector("form");
    form?.addEventListener("submit", (event) => {
      event.preventDefault();
      let valid = true;
      form.querySelectorAll("[required]").forEach((input) => {
        if (input.closest("[hidden]")) return;
        const error = form.querySelector(`[data-error-for="${input.id}"]`);
        let message = "";
        if (!input.value.trim()) message = "Bu alan zorunludur.";
        else if (input.type === "email" && !/^\S+@\S+\.\S+$/.test(input.value)) message = "Geçerli bir e-posta adresi girin.";
        else if (input.type === "password" && input.value.length < 8) message = "Şifre en az 8 karakter olmalıdır.";
        input.setAttribute("aria-invalid", String(Boolean(message)));
        if (error) error.textContent = message;
        valid = valid && !message;
      });
      if (!valid) {
        form.querySelector('[aria-invalid="true"]')?.focus();
        return;
      }
      const status = authRoot.querySelector("[data-form-status]");
      status.dataset.visible = "true";
      status.textContent = "Arayüz doğrulaması başarılı. Kimlik servisi bu yerel önizlemede henüz bağlı değil.";
      status.focus();
    });
  }

  const billing = document.querySelector("[data-billing-toggle]");
  billing?.addEventListener("click", (event) => {
    const button = event.target.closest("button");
    if (!button) return;
    billing.querySelectorAll("button").forEach((item) => item.setAttribute("aria-pressed", String(item === button)));
    const yearly = button.dataset.billing === "yearly";
    document.querySelectorAll("[data-monthly-price]").forEach((amount) => {
      amount.textContent = yearly ? amount.dataset.yearlyPrice : amount.dataset.monthlyPrice;
    });
    document.querySelectorAll("[data-period]").forEach((period) => {
      period.textContent = yearly ? "aylık · yıllık faturalandırılır" : "aylık";
    });
  });
})();
