/* Run against the real local API: WEBSITE_BASE_URL=http://127.0.0.1:9091 node --test scripts/tests/website.e2e.cjs
 * Install dependencies with pnpm install. Set CHROME_PATH when Chrome is not in a standard location.
 * Downloads and third-party calls are fixtures: this suite never installs software or sends messages.
 */
const { test, before, after } = require('node:test');
const assert = require('node:assert/strict');
const { createRequire } = require('node:module');
const path = require('node:path');
const fs = require('node:fs');
const { chromium } = createRequire(path.resolve(__dirname, '../../api/package.json'))(
  'playwright-core',
);
const base = process.env.WEBSITE_BASE_URL || 'http://127.0.0.1:9091';
if (!['127.0.0.1', 'localhost'].includes(new URL(base).hostname))
  throw Error('Use a local test server');
const routes = [
  '/',
  '/agent',
  '/docs',
  '/blog',
  '/changelog',
  '/404.html',
  '/blog/your-ai-assistant-lives-in-the-wrong-place',
  '/blog/i-gave-my-keyboard-shortcut-a-terminal-and-a-browser',
  '/blog/a-desktop-agent-built-around-your-work',
];
let browser;
before(async () => {
  const candidates = [
    process.env.CHROME_PATH,
    '/Applications/Google Chrome.app/Contents/MacOS/Google Chrome',
    '/usr/bin/chromium',
    '/usr/bin/google-chrome',
  ].filter(Boolean);
  const executablePath = candidates.find((p) => fs.existsSync(p));
  if (!executablePath) throw Error('Install Chrome or set CHROME_PATH');
  browser = await chromium.launch({ executablePath, headless: true });
});
after(async () => {
  await browser?.close();
});
async function context(options = {}) {
  const c = await browser.newContext({ reducedMotion: 'reduce', ...options });
  await c.route('https://getomnikey.com/downloads/stats', (r) =>
    r.fulfill({ json: { macos: 2, windows: 3 } }),
  );
  await c.route('https://api.github.com/repos/GurinderRawala/OmniKey-AI', (r) =>
    r.fulfill({ json: { stargazers_count: 10 } }),
  );
  return c;
}
async function goto(p, route) {
  const r = await p.goto(base + route, { waitUntil: 'networkidle' });
  if (r) assert.equal(r.status(), 200, route); // Same-document hash navigation has no HTTP response.
  await p.evaluate(() => document.fonts.ready);
}

test('all pages: dark-only despite saved preferences, five widths, images, metadata, anchors and internal URLs', async () => {
  const c = await context();
  const p = await c.newPage();
  const checked = new Set();
  const errors = [];
  p.on('pageerror', (e) => errors.push(e.message));
  const descriptions = new Set(),
    titles = new Set();
  for (const theme of ['light', 'dark']) {
    await c.addInitScript((t) => localStorage.setItem('omnikey-theme', t), theme);
    for (const route of routes)
      for (const width of [320, 375, 768, 1024, 1440]) {
        await p.setViewportSize({ width, height: 900 });
        await goto(p, route);
        await p.evaluate(async () => {
          await Promise.all(
            [...document.images].map((i) => {
              i.loading = 'eager';
              return i.decode();
            }),
          );
        });
        assert.equal(await p.locator('html').getAttribute('data-theme'), 'dark');
        assert.equal(await p.locator('.theme-control, [data-theme-switch]').count(), 0);
        assert.equal(
          await p.evaluate(() => document.documentElement.scrollWidth > innerWidth),
          false,
          `${theme} ${route} ${width}`,
        );
        assert.equal(await p.locator('h1').count(), 1, route);
        assert.equal(await p.locator('img:not([alt])').count(), 0, route);
        if (width !== 1440 || theme !== 'light') continue;
        const meta = await p.evaluate(() => ({
          title: document.title,
          description: document.querySelector('meta[name=description]')?.content,
          canonical: document.querySelector('link[rel=canonical]')?.href,
          robots: document.querySelector('meta[name=robots]')?.content,
          schema: [...document.querySelectorAll('script[type="application/ld+json"]')].map((e) =>
            JSON.parse(e.textContent),
          ),
          social: document.querySelector('meta[property="og:image"]')?.content,
        }));
        assert(meta.title && meta.description);
        assert(!titles.has(meta.title));
        titles.add(meta.title);
        assert(!descriptions.has(meta.description), 'Duplicate description: ' + route);
        descriptions.add(meta.description);
        if (route !== '/404.html') {
          assert.equal(meta.canonical, 'https://getomnikey.com' + (route === '/' ? '/' : route));
          assert(meta.social);
          assert(!meta.robots.includes('noindex'));
        } else assert(meta.robots.includes('noindex'));
        for (const href of await p
          .locator('a[href]')
          .evaluateAll((es) => es.map((e) => e.getAttribute('href')))) {
          if (href.startsWith('#')) {
            assert(
              await p.evaluate(
                (h) => !!document.getElementById(decodeURIComponent(h.slice(1))),
                href,
              ),
              `${route}: ${href}`,
            );
            continue;
          }
          if (
            !href.startsWith('/') ||
            href.startsWith('//') ||
            /\/(?:macos\/download|windows\/installer)/.test(href) ||
            checked.has(href)
          )
            continue;
          checked.add(href);
          const response = await c.request.get(base + href);
          assert(response.ok(), `${href}: ${response.status()}`);
        }
      }
  }
  assert.deepEqual(errors, []);
  await c.close();
});

test('dark-only: ignores OS, saved light preference, reloads and cross-tab changes', async () => {
  const c = await context({ colorScheme: 'light' });
  await c.addInitScript(() => localStorage.setItem('omnikey-theme', 'light'));
  const p = await c.newPage();
  await goto(p, '/');
  const assertDark = async (page) => {
    assert.equal(await page.locator('html').getAttribute('data-theme'), 'dark');
    assert.equal(
      await page.evaluate(() => getComputedStyle(document.documentElement).colorScheme),
      'dark',
    );
    assert.equal(await page.locator('meta[name="theme-color"]').getAttribute('content'), '#101114');
    assert.equal(
      await page.locator('.theme-control, [data-theme-switch], [data-theme-system]').count(),
      0,
    );
  };
  await assertDark(p);
  await p.reload();
  await assertDark(p);
  const other = await c.newPage();
  await goto(other, '/docs');
  await p.evaluate(() => {
    localStorage.setItem('omnikey-theme', 'dark');
    localStorage.setItem('omnikey-theme', 'light');
  });
  await assertDark(other);
  await p.emulateMedia({ colorScheme: 'dark' });
  await assertDark(p);
  await p.emulateMedia({ colorScheme: 'light' });
  await assertDark(p);
  await c.close();
  for (const type of ['unknown', 'blocked']) {
    const fallback = await context();
    await fallback.addInitScript((type) => {
      window.matchMedia = () => {
        if (type === 'blocked') throw Error('unavailable');
        return { matches: false, addEventListener() {} };
      };
      if (type === 'blocked')
        Object.defineProperty(window, 'localStorage', {
          get() {
            throw Error('blocked');
          },
        });
    }, type);
    const page = await fallback.newPage();
    await goto(page, '/blog');
    assert.equal(await page.locator('html').getAttribute('data-theme'), 'dark');
    await fallback.close();
  }
});

test('mobile menu: every page, first/last keyboard boundary, Escape, no hidden focus', async () => {
  const c = await context({ viewport: { width: 375, height: 900 } });
  const p = await c.newPage();
  for (const route of routes.filter((r) => r !== '/404.html')) {
    await goto(p, route);
    await p.keyboard.press('Tab');
    assert(await p.locator('.skip-link').evaluate((e) => document.activeElement === e));
    const button = p.getByRole('button', { name: 'Open menu', exact: true });
    await button.click();
    const items = p.locator('#mobile-menu a, #mobile-menu button');
    await p.locator('#nav-hamburger').focus();
    await p.keyboard.press('Shift+Tab');
    assert(await items.last().evaluate((e) => document.activeElement === e));
    await p.keyboard.press('Tab');
    assert(await p.locator('#nav-hamburger').evaluate((e) => document.activeElement === e));
    await p.keyboard.press('Escape');
    assert(await p.locator('#mobile-menu').isHidden());
    assert.equal(await p.locator('main').evaluate((e) => e.inert), false);
  }
  await c.close();
});

test('every code-copy button: clipboard success, denied permission and missing API', async () => {
  const c = await context({ permissions: ['clipboard-read', 'clipboard-write'] });
  const p = await c.newPage();
  for (const route of routes.filter((r) => r !== '/404.html')) {
    await goto(p, route);
    for (const button of await p.locator('pre:visible .copy-btn').all()) {
      const expected = await button.locator('..').locator('code').innerText();
      await button.click();
      await p.waitForFunction(() =>
        [...document.querySelectorAll('.copy-btn')].some((b) => b.dataset.state === 'copied'),
      );
      assert.equal(await p.evaluate(() => navigator.clipboard.readText()), expected.trim());
    }
  }
  for (const mode of ['denied', 'missing']) {
    await goto(p, '/agent');
    await p.evaluate((mode) => {
      Object.defineProperty(navigator, 'clipboard', {
        configurable: true,
        value:
          mode === 'missing' ? undefined : { writeText: () => Promise.reject(Error('denied')) },
      });
      document.execCommand = () => false;
    }, mode);
    const button = p.locator('.copy-btn').first();
    await button.click();
    await button.waitFor({ state: 'visible' });
    await p.waitForFunction(() => document.querySelector('.copy-btn').dataset.state === 'error');
  }
  await c.close();
});

test('all installer tabs expose selected state and matching panel', async () => {
  const c = await context();
  const p = await c.newPage();
  await goto(p, '/');
  for (const tab of await p.locator('.code-tab').all()) {
    await tab.click();
    assert.equal(await tab.getAttribute('aria-pressed'), 'true');
    assert(
      await tab.evaluate((tab) => {
        const panel = tab
          .closest('.code-block')
          .querySelector(`[data-code-content="${tab.dataset.codeTab}"]`);
        return panel && !panel.hidden && getComputedStyle(panel).display !== 'none';
      }),
    );
  }
  await c.close();
});

test('docs sections, direct links, short last section and 200% zoom', async () => {
  const c = await context();
  const p = await c.newPage();
  for (const width of [375, 768, 1440]) {
    await p.setViewportSize({ width, height: 900 });
    await goto(p, '/docs');
    for (const link of await p.locator('#docs-sidebar a[href^="#"]').all()) {
      const hash = await link.getAttribute('href');
      await link.click();
      await p.waitForFunction(
        (hash) => document.querySelector('#docs-sidebar .is-active')?.getAttribute('href') === hash,
        hash,
      );
      assert.equal(await link.getAttribute('aria-current'), 'location');
      assert(
        await p.evaluate(
          (h) =>
            document.querySelector(h).getBoundingClientRect().top >=
            document.querySelector('.nav').getBoundingClientRect().bottom,
          hash,
        ),
      );
    }
  }
  await goto(p, '/docs#mcp-servers');
  await p.waitForFunction(
    () => document.querySelector('#docs-sidebar .is-active')?.hash === '#mcp-servers',
  );
  await p.setViewportSize({ width: 1280, height: 900 });
  await p.evaluate(() => (document.body.style.zoom = '200%'));
  assert.equal(await p.evaluate(() => document.documentElement.scrollWidth > innerWidth), false);
  await c.close();
});

test('download chooser: no automatic request, both bundles, Escape/backdrop and focus', async () => {
  const c = await context();
  const p = await c.newPage();
  let count = 0;
  await c.route(/\/(?:macos\/download|windows\/installer)$/, (r) => {
    count++;
    return r.fulfill({
      status: 200,
      body: 'fixture',
      headers: {
        'content-type': 'application/octet-stream',
        'content-disposition': 'attachment; filename="test-bundle.txt"',
      },
    });
  });
  for (const route of routes.filter((r) => r !== '/404.html')) {
    await goto(p, route);
    const trigger = p.locator('[data-platform-download],#platform-download').first();
    await trigger.click();
    assert.equal(count, 0);
    assert(await p.locator('dialog').isVisible());
    assert.equal(await p.locator('dialog a[href="/windows/download"]').count(), 0);
    await p.keyboard.press('Escape');
    assert(await p.locator('dialog').isHidden());
    assert(await trigger.evaluate((e) => document.activeElement === e));
    for (const destination of ['/macos/download', '/windows/installer']) {
      await trigger.click();
      await Promise.all([
        p.waitForEvent('download'),
        p.locator(`dialog a[href="${destination}"]`).click(),
      ]);
      assert(await p.locator('dialog').isHidden());
    }
    count = 0;
  }
  await goto(p, '/');
  await p.evaluate(() => window.__omnikeyShowStarModal());
  await p.waitForTimeout(250);
  assert(await p.locator('#star-modal').isVisible());
  await p.keyboard.press('Escape');
  assert(await p.locator('#star-modal').isHidden());
  assert.equal(await p.locator('main').evaluate((e) => e.inert), false);
  await c.close();
});

test('download totals: shared request, formatted aggregate, zero and unavailable stats', async () => {
  for (const route of ['/', '/agent']) {
    for (const fixture of [
      { json: { macos: 1234, windows: 5678 }, expected: 6912 },
      { json: { macos: 0, windows: 0 }, expected: 0 },
      { json: { macos: '1234', windows: 1 }, expected: null },
      { json: { macos: -1, windows: 2 }, expected: null },
      { json: { macos: 1.5, windows: 2 }, expected: null },
      { json: {}, expected: null },
      { status: 503, body: 'Unavailable', expected: null },
      { status: 200, body: 'not json', expected: null },
    ]) {
      const c = await context();
      let requests = 0;
      await c.route('https://getomnikey.com/downloads/stats', (r) => {
        requests++;
        const { expected, ...response } = fixture;
        return r.fulfill(response);
      });
      const p = await c.newPage();
      await goto(p, route);
      const trigger = p
        .locator(
          '.hero-actions [data-platform-download], .hero .btn[data-platform-download], [data-platform-download]',
        )
        .first();
      await trigger.click();
      const count = p.locator('.download-dialog-count');
      if (fixture.expected === null) assert(await count.isHidden());
      else {
        assert(await count.isVisible());
        const expected = await p.evaluate(
          (n) => `${n.toLocaleString()} download requests`,
          fixture.expected,
        );
        assert.equal(await count.textContent(), expected);
      }
      assert.equal(await p.locator('dialog a').count(), 2);
      await p.keyboard.press('Escape');
      await trigger.click();
      assert.equal(requests, 1, 'Reopening must reuse the page request');
      await c.close();
    }
  }
});

test('download totals can arrive after the dialog opens', async () => {
  const c = await context();
  let release;
  const responseReady = new Promise((resolve) => {
    release = resolve;
  });
  await c.route('https://getomnikey.com/downloads/stats', async (r) => {
    await responseReady;
    await r.fulfill({ json: { macos: 2, windows: 3 } });
  });
  const p = await c.newPage();
  await p.goto(base + '/agent', { waitUntil: 'domcontentloaded' });
  await p.locator('[data-platform-download]').first().click();
  assert(await p.locator('.download-dialog-count').isHidden());
  release();
  await p.locator('.download-dialog-count').waitFor({ state: 'visible' });
  assert.equal(await p.locator('.download-dialog-count').textContent(), '5 download requests');
  assert(await p.locator('dialog').isVisible());
  await c.close();
});

test('actual Express redirects and 404 status/robots', async () => {
  const c = await context();
  for (const [alias, target] of [
    ['/index.html', '/'],
    ['/docs/', '/docs'],
    ['/docs.html', '/docs'],
    ['/agent/', '/agent'],
    ['/agent.html', '/agent'],
    ['/blog/', '/blog'],
    ['/blog.html', '/blog'],
    ['/changelog/', '/changelog'],
    ['/changelog.html', '/changelog'],
  ]) {
    const r = await c.request.get(base + alias, { maxRedirects: 0 });
    assert.equal(r.status(), 301, alias);
    assert.equal(r.headers().location, target);
  }
  for (const route of ['/definitely-not-a-page', '/blog/not-a-post']) {
    const r = await c.request.get(base + route, { headers: { accept: 'text/html' } });
    assert.equal(r.status(), 404);
    assert((await r.text()).includes('noindex, follow'));
  }
  await c.close();
});

test('shared code blocks: no header row, fixed copy rail, horizontal scroll, saved preferences ignored', async () => {
  const c = await context();
  const p = await c.newPage();
  for (const theme of ['light', 'dark']) {
    await c.addInitScript((t) => localStorage.setItem('omnikey-theme', t), theme);
    for (const width of [320, 768, 1440]) {
      await p.setViewportSize({ width, height: 900 });
      for (const route of [
        '/',
        '/agent',
        '/docs',
        '/blog/a-desktop-agent-built-around-your-work',
      ]) {
        await goto(p, route);
        for (const pre of await p.locator('pre.code-copy:visible').all()) {
          const result = await pre.evaluate((pre) => {
            const code = pre.querySelector('code'),
              button = pre.querySelector('.copy-btn');
            const a = pre.getBoundingClientRect(),
              text = code.getBoundingClientRect(),
              before = button.getBoundingClientRect();
            code.scrollLeft = 100000;
            const after = button.getBoundingClientRect();
            return {
              padding: getComputedStyle(pre).paddingTop,
              offset: text.top - a.top,
              buttonDelta: after.left - before.left,
              overlap: text.right > after.left,
              buttons: pre.querySelectorAll('.copy-btn').length,
              scroll: getComputedStyle(code).overflowX,
            };
          });
          assert.equal(result.padding, '0px', `${theme} ${route} ${width}`);
          assert(result.offset <= 2, JSON.stringify(result));
          assert.equal(result.buttonDelta, 0);
          assert.equal(result.overlap, false);
          assert.equal(result.buttons, 1);
          assert.equal(result.scroll, 'auto');
        }
        assert.equal(
          await p.evaluate(() => document.documentElement.scrollWidth > innerWidth),
          false,
        );
      }
    }
  }
  // The fallback must really copy when the native API is absent, not claim success.
  await goto(p, '/agent');
  await p.evaluate(() =>
    Object.defineProperty(navigator, 'clipboard', { configurable: true, value: undefined }),
  );
  await p.locator('.copy-btn').first().click();
  await p.waitForFunction(() => document.querySelector('.copy-btn').dataset.state === 'copied');
  assert(await p.locator('.code-copy-status').first().textContent());
  await c.close();
});
