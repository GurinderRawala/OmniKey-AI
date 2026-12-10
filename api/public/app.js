document.querySelectorAll('#year').forEach((node) => {
  node.textContent = new Date().getFullYear();
});

// Fetch total download count and display above download buttons
(function () {
  fetch('https://getomnikey.com/downloads/stats')
    .then((r) => (r.ok ? r.json() : Promise.reject(r.status)))
    .then((data) => {
      const total = (data.macos || 0) + (data.windows || 0);
      if (total <= 0) return;
      const formatted = total.toLocaleString();
      const label = `${formatted} total downloads`;
      ['hero', 'cta'].forEach((id) => {
        const badge = document.getElementById(`download-count-${id}`);
        const text = document.getElementById(`download-count-${id}-text`);
        if (badge && text) {
          text.textContent = label;
          badge.hidden = false;
        }
      });
    })
    .catch(() => {
      /* silently skip if unavailable */
    });
})();

// Detect platform and highlight the matching download button
(function () {
  const ua = navigator.userAgent.toLowerCase();
  const isMac = /mac/.test(ua);
  const isWin = /win/.test(ua);
  const canRenderLucide =
    typeof window.lucide !== 'undefined' && typeof window.lucide.createIcons === 'function';

  function renderIcons(nodes) {
    if (!canRenderLucide) return;
    window.lucide.createIcons({ nodes });
  }

  if (isMac) {
    document.querySelectorAll('.btn-mac').forEach((el) => el.classList.add('btn-active'));
  } else if (isWin) {
    document.querySelectorAll('.btn-win').forEach((el) => el.classList.add('btn-active'));
  }

  // Copy-to-clipboard for code blocks
  document.querySelectorAll('pre').forEach((pre) => {
    const btn = document.createElement('button');
    btn.className = 'copy-btn';
    btn.type = 'button';
    btn.setAttribute('aria-label', 'Copy');
    btn.innerHTML = canRenderLucide ? '<i data-lucide="copy"></i>' : 'Copy';
    pre.appendChild(btn);
    renderIcons([btn]);

    btn.addEventListener('click', () => {
      const code = pre.querySelector('code');
      Promise.resolve()
        .then(() => navigator.clipboard.writeText(code?.textContent?.trim() ?? ''))
        .then(() => {
          btn.textContent = 'Copied';
          btn.setAttribute('aria-label', 'Command copied');
        })
        .catch(() => {
          btn.textContent = 'Select text';
          btn.setAttribute('aria-label', 'Copy unavailable; select command text');
        })
        .finally(() => {
          setTimeout(() => {
            btn.innerHTML = canRenderLucide ? '<i data-lucide="copy"></i>' : 'Copy';
            btn.setAttribute('aria-label', 'Copy');
            renderIcons([btn]);
          }, 2000);
        });
    });
  });

  // Inline install command tab switcher
  document.querySelectorAll('.code-tab').forEach((tab) => {
    tab.addEventListener('click', () => {
      const target = tab.dataset.codeTab;
      const block = tab.closest('.code-block');
      block.querySelectorAll('.code-tab').forEach((t) => {
        t.classList.remove('active');
        t.setAttribute('aria-pressed', 'false');
      });
      tab.classList.add('active');
      tab.setAttribute('aria-pressed', 'true');
      block.querySelectorAll('[data-code-content]').forEach((panel) => {
        panel.hidden = panel.dataset.codeContent !== target;
      });
    });
  });

  document
    .querySelectorAll('.code-tab')
    .forEach((tab) => tab.setAttribute('aria-pressed', String(tab.classList.contains('active'))));

  // Authenticated-browsing manual-setup tab switcher
  function activateAuthTab(tab) {
    const target = tab.dataset.authTab;
    const box = tab.closest('.auth-setup-box');
    box.querySelectorAll('.auth-tab').forEach((t) => t.classList.remove('auth-tab-active'));
    tab.classList.add('auth-tab-active');
    box.querySelectorAll('[data-auth-panel]').forEach((panel) => {
      panel.hidden = panel.dataset.authPanel !== target;
    });
  }

  document.querySelectorAll('.auth-tab').forEach((tab) => {
    tab.addEventListener('click', () => activateAuthTab(tab));
  });

  // Pre-select the tab matching the visitor's OS — AppleScript is default on macOS (easiest setup)
  const defaultAuthTab = isWin ? 'win' : 'mac-as';
  document.querySelectorAll('.auth-tabs').forEach((tabList) => {
    const match = tabList.querySelector(`[data-auth-tab="${defaultAuthTab}"]`);
    if (match) activateAuthTab(match);
  });

  // Content is visible from first paint, including with reduced motion.
  document.querySelectorAll('.scroll-reveal').forEach((el) => el.classList.add('visible'));
})();

// ── Mobile menu ──
(function () {
  const btn = document.getElementById('nav-hamburger');
  const menu = document.getElementById('mobile-menu');
  if (!btn || !menu) return;

  let lastFocused = null;
  const background = () =>
    Array.from(document.body.children).filter(
      (node) =>
        !['SCRIPT', 'STYLE', 'LINK'].includes(node.tagName) &&
        !node.contains(menu) &&
        !node.classList.contains('skip-link'),
    );
  function setOpen(open) {
    btn.setAttribute('aria-expanded', String(open));
    btn.setAttribute('aria-label', open ? 'Close menu' : 'Open menu');
    document.body.classList.toggle('mobile-menu-open', open);
    menu.hidden = !open;
    menu.setAttribute('data-open', String(open));
    background().forEach((node) => {
      node.inert = open;
    });
    if (open) {
      lastFocused = document.activeElement;
      menu.querySelector('a')?.focus();
    } else if (lastFocused) {
      btn.focus();
      lastFocused = null;
    }
  }
  btn.closest('.nav').addEventListener('keydown', (event) => {
    if (event.key !== 'Tab' || btn.getAttribute('aria-expanded') !== 'true') return;
    const items = [btn, ...menu.querySelectorAll('a, button')];
    const first = items[0],
      last = items[items.length - 1];
    if (event.shiftKey && document.activeElement === first) {
      event.preventDefault();
      last.focus();
    } else if (!event.shiftKey && document.activeElement === last) {
      event.preventDefault();
      first.focus();
    }
  });

  btn.addEventListener('click', () => {
    const open = btn.getAttribute('aria-expanded') === 'true';
    setOpen(!open);
  });

  // Close when a link inside is clicked
  menu.querySelectorAll('a').forEach((a) => {
    a.addEventListener('click', () => setOpen(false));
  });

  // Close on Escape
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && btn.getAttribute('aria-expanded') === 'true') {
      setOpen(false);
      btn.focus();
    }
  });

  // Close if viewport resizes to desktop
  const mq = window.matchMedia('(min-width: 861px)');
  mq.addEventListener('change', (e) => {
    if (e.matches) setOpen(false);
  });
})();

// ── Star-on-GitHub modal ──
(function () {
  const modal = document.getElementById('star-modal');
  if (!modal) return;

  const STORAGE_KEY = 'omnikey-star-modal-v1';
  const REPO = 'GurinderRawala/OmniKey-AI';
  const OPEN_DELAY_MS = 1200;
  const COOLDOWN_DAYS = 14;
  const ONE_DAY = 24 * 60 * 60 * 1000;

  function readState() {
    try {
      return JSON.parse(localStorage.getItem(STORAGE_KEY) || '{}');
    } catch (_) {
      return {};
    }
  }
  function writeState(patch) {
    try {
      const next = Object.assign(readState(), patch);
      localStorage.setItem(STORAGE_KEY, JSON.stringify(next));
    } catch (_) {
      /* storage disabled — ignore */
    }
  }
  function shouldShow() {
    const s = readState();
    if (s.starred) return false; // they clicked star — never bug them again
    if (!s.lastShownAt) return true;
    return Date.now() - s.lastShownAt > COOLDOWN_DAYS * ONE_DAY;
  }

  let lastFocused = null;

  function open() {
    if (modal.getAttribute('data-open') === 'true') return;
    lastFocused = document.activeElement;
    modal.hidden = false;
    document.body.classList.add('star-modal-open');
    requestAnimationFrame(() => modal.setAttribute('data-open', 'true'));
    writeState({ lastShownAt: Date.now() });
    Array.from(document.body.children)
      .filter((node) => node !== modal && !['SCRIPT', 'STYLE'].includes(node.tagName))
      .forEach((node) => {
        node.inert = true;
      });
    // Focus the primary CTA for keyboard users
    const cta = document.getElementById('star-modal-cta');
    if (cta) setTimeout(() => cta.focus({ preventScroll: true }), 220);
    // Fetch star count once per session
    fetchStars();
  }

  function close() {
    if (modal.getAttribute('data-open') !== 'true' && !modal.hidden) return;
    modal.setAttribute('data-open', 'false');
    document.body.classList.remove('star-modal-open');
    modal.hidden = true;
    Array.from(document.body.children)
      .filter((node) => node !== modal && !['SCRIPT', 'STYLE'].includes(node.tagName))
      .forEach((node) => {
        node.inert = false;
      });
    if (lastFocused && typeof lastFocused.focus === 'function') {
      try {
        lastFocused.focus({ preventScroll: true });
      } catch (_) {}
    }
  }

  // Close handlers
  modal.querySelectorAll('[data-star-close]').forEach((el) => {
    el.addEventListener('click', close);
  });
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Tab' && modal.getAttribute('data-open') === 'true') {
      const items = [...modal.querySelectorAll('a,button')];
      if (e.shiftKey && document.activeElement === items[0]) {
        e.preventDefault();
        items.at(-1).focus();
      } else if (!e.shiftKey && document.activeElement === items.at(-1)) {
        e.preventDefault();
        items[0].focus();
      }
    }
    if (e.key === 'Escape' && modal.getAttribute('data-open') === 'true') {
      close();
    }
  });

  // Star CTA — record click + close
  const cta = document.getElementById('star-modal-cta');
  if (cta) {
    cta.addEventListener('click', () => {
      writeState({ starred: true, starredAt: Date.now() });
      // Let the new tab open, then close the modal
      setTimeout(close, 120);
    });
  }

  // Fetch star count (best-effort, silent on failure)
  let starsFetched = false;
  function fetchStars() {
    if (starsFetched) return;
    starsFetched = true;
    fetch('https://api.github.com/repos/' + REPO, {
      headers: { Accept: 'application/vnd.github+json' },
    })
      .then((r) => (r.ok ? r.json() : Promise.reject(r.status)))
      .then((data) => {
        const count = typeof data.stargazers_count === 'number' ? data.stargazers_count : null;
        if (count == null) return;
        const box = document.getElementById('star-modal-stats');
        const num = document.getElementById('star-modal-stats-num');
        if (box && num) {
          num.textContent = count.toLocaleString();
          box.hidden = false;
        }
      })
      .catch(() => {
        /* silently skip */
      });
  }

  // Intercept download clicks — let the download proceed, then show the modal
  const DOWNLOAD_SELECTOR = 'a[href="/macos/download"], a[href="/windows/download"]';
  document.querySelectorAll(DOWNLOAD_SELECTOR).forEach((link) => {
    link.addEventListener('click', (event) => {
      if (link.matches('[data-platform-download], #platform-download') || event.defaultPrevented)
        return;
      if (!shouldShow()) return;
      // Don't preventDefault — we want the actual download to start.
      setTimeout(open, OPEN_DELAY_MS);
    });
  });

  // Expose a manual trigger for testing / future entry points
  window.__omnikeyShowStarModal = open;
})();

// ── Render any remaining static [data-lucide] icons in the markup ──
(function () {
  if (typeof window.lucide === 'undefined' || typeof window.lucide.createIcons !== 'function') {
    return;
  }
  const nodes = document.querySelectorAll('[data-lucide]');
  if (nodes.length) window.lucide.createIcons({ nodes: Array.from(nodes) });
})();

// ── Docs: reading progress + sidebar scroll-spy ──
(function () {
  const sidebar = document.getElementById('docs-sidebar');
  const bar = document.getElementById('docs-progress-bar');
  if (!sidebar && !bar) return;

  const links = sidebar ? Array.from(sidebar.querySelectorAll('a[href^="#"]')) : [];
  const sections = links
    .map((link) => document.getElementById(link.getAttribute('href').slice(1)))
    .filter(Boolean);

  let ticking = false;

  function update() {
    ticking = false;

    if (bar) {
      const max = document.documentElement.scrollHeight - window.innerHeight;
      const ratio = max > 0 ? Math.min(1, Math.max(0, window.scrollY / max)) : 0;
      bar.style.width = (ratio * 100).toFixed(2) + '%';
    }

    if (!sections.length) return;
    const offset = parseFloat(getComputedStyle(document.documentElement).scrollPaddingTop) || 96;
    const line = offset + 2;
    let active = 0;
    sections.forEach((section, i) => {
      if (section.getBoundingClientRect().top <= line) active = i;
    });
    // The final section can be too short to reach the header offset before page end.
    if (window.scrollY + window.innerHeight >= document.documentElement.scrollHeight - 2) {
      active = sections.length - 1;
    }
    links.forEach((link, i) => {
      link.classList.toggle('is-active', i === active);
      if (i === active) link.setAttribute('aria-current', 'location');
      else link.removeAttribute('aria-current');
    });
  }

  function onScroll() {
    if (ticking) return;
    ticking = true;
    window.requestAnimationFrame(update);
  }

  window.addEventListener('scroll', onScroll, { passive: true });
  window.addEventListener('resize', onScroll);
  window.addEventListener('hashchange', onScroll);
  window.addEventListener('load', onScroll);
  if (document.fonts) document.fonts.ready.then(onScroll);
  update();
})();

// Let visitors choose a desktop installer instead of guessing their platform.
(function () {
  const triggers = document.querySelectorAll('[data-platform-download], #platform-download');
  if (!triggers.length) return;
  const dialog = document.createElement('dialog');
  dialog.className = 'download-dialog';
  dialog.setAttribute('aria-labelledby', 'download-dialog-title');
  dialog.setAttribute('aria-describedby', 'download-dialog-description');
  dialog.innerHTML = `
    <button type="button" class="download-dialog-close" aria-label="Close download options" autofocus>×</button>
    <h2 id="download-dialog-title">Download OmniKey</h2>
    <p id="download-dialog-description">Choose the desktop app for your computer.</p>
    <div class="download-dialog-options">
      <a href="/macos/download"><strong>Download for macOS</strong><span>DMG installer</span></a>
      <a href="/windows/download"><strong>Download for Windows</strong><span>Windows x64 ZIP</span></a>
    </div>`;
  document.body.append(dialog);
  let opener = null;
  triggers.forEach((link) => {
    link.setAttribute('aria-haspopup', 'dialog');
    link.addEventListener('click', (event) => {
      if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey)
        return;
      event.preventDefault();
      opener = link;
      dialog.showModal();
    });
  });
  dialog.querySelector('button').addEventListener('click', () => dialog.close());
  dialog.addEventListener('click', (event) => {
    const rect = dialog.getBoundingClientRect();
    if (
      event.target === dialog &&
      (event.clientX < rect.left ||
        event.clientX > rect.right ||
        event.clientY < rect.top ||
        event.clientY > rect.bottom)
    )
      dialog.close();
  });
  dialog
    .querySelectorAll('a')
    .forEach((link) => link.addEventListener('click', () => dialog.close()));
  dialog.addEventListener('close', () => opener?.focus({ preventScroll: true }));
})();
