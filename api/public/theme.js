// Resolve before first paint: explicit choice, OS preference, then dark.
(function () {
  const key = 'omnikey-theme';
  const root = document.documentElement;
  let preference = 'system';
  let media = null;
  try {
    const saved = localStorage.getItem(key);
    if (saved === 'light' || saved === 'dark') preference = saved;
  } catch {
    /* Storage is optional. */
  }
  try {
    media = window.matchMedia('(prefers-color-scheme: dark)');
  } catch {
    /* Dark fallback. */
  }
  function apply() {
    let resolved = preference;
    if (resolved === 'system') {
      resolved = 'dark';
      try {
        if (media?.matches) resolved = 'dark';
        else if (window.matchMedia('(prefers-color-scheme: light)').matches) resolved = 'light';
      } catch {
        /* Unknown OS setting stays dark. */
      }
    }
    root.dataset.theme = resolved;
    root.style.colorScheme = resolved;
    document
      .querySelector('meta[name="theme-color"]')
      ?.setAttribute('content', resolved === 'light' ? '#f5f2eb' : '#141416');
    document.querySelectorAll('[data-theme-switch]').forEach((button) => {
      button.setAttribute('aria-checked', String(resolved === 'dark'));
    });
    document.querySelectorAll('[data-theme-system]').forEach((button) => {
      button.hidden = preference === 'system';
    });
  }
  apply();
  media?.addEventListener?.('change', () => {
    if (preference === 'system') apply();
  });
  window.addEventListener('storage', (event) => {
    if (event.key !== key && event.key !== null) return;
    if (event.storageArea && event.storageArea !== localStorage) return;
    preference =
      event.newValue === 'light' || event.newValue === 'dark' ? event.newValue : 'system';
    apply();
  });
  document.addEventListener('DOMContentLoaded', () => {
    const control = document.createElement('div');
    control.className = 'theme-control';
    control.innerHTML = `
      <button type="button" class="theme-switch" data-theme-switch role="switch" aria-label="Dark mode" aria-checked="false" title="Toggle light and dark mode">
        <svg class="theme-sun" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" aria-hidden="true"><circle cx="12" cy="12" r="4"/><path d="M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.5 1.5m11 11L19 19M5 19l1.5-1.5m11-11L19 5"/></svg>
        <svg class="theme-moon" width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.6" aria-hidden="true"><path d="M20.5 14a9 9 0 0 1-10.5-10.5A9 9 0 1 0 20.5 14Z"/></svg>
        <span class="theme-switch-thumb" aria-hidden="true"></span>
      </button>
      <button type="button" class="theme-system" data-theme-system title="Use system theme" aria-label="Use system theme" hidden>Auto</button>`;
    const host =
      document.querySelector('.nav-inner') ||
      document.querySelector('.error-card') ||
      document.body;
    host.append(control);
    function save(next) {
      preference = next;
      try {
        if (preference === 'system') localStorage.removeItem(key);
        else localStorage.setItem(key, preference);
      } catch {
        /* Keep choice for this page. */
      }
      apply();
    }
    control.querySelector('[data-theme-switch]').addEventListener('click', () => {
      save(root.dataset.theme === 'dark' ? 'light' : 'dark');
    });
    control.querySelector('[data-theme-system]').addEventListener('click', () => save('system'));
    apply();
  });
})();
