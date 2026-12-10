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
    document.querySelectorAll('[data-theme-select]').forEach((select) => {
      select.value = preference;
    });
  }
  apply();
  media?.addEventListener?.('change', () => {
    if (preference === 'system') apply();
  });
  window.addEventListener('storage', (event) => {
    if (event.key !== key && event.key !== null) return;
    preference =
      event.newValue === 'light' || event.newValue === 'dark' ? event.newValue : 'system';
    apply();
  });
  document.addEventListener('DOMContentLoaded', () => {
    const label = document.createElement('label');
    label.className = 'theme-control';
    label.innerHTML =
      '<span>Theme</span><select data-theme-select aria-label="Website theme"><option value="system">System</option><option value="light">Light</option><option value="dark">Dark</option></select>';
    const host =
      document.querySelector('.nav-inner') ||
      document.querySelector('.error-card') ||
      document.body;
    host.append(label);
    label.querySelector('select').addEventListener('change', (event) => {
      preference = event.target.value;
      try {
        if (preference === 'system') localStorage.removeItem(key);
        else localStorage.setItem(key, preference);
      } catch {
        /* Keep choice for this page. */
      }
      apply();
    });
    apply();
  });
})();
