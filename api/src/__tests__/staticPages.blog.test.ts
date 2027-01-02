import fs from 'fs';
import path from 'path';
import { describe, expect, it } from 'vitest';

const publicDir = path.join(__dirname, '..', '..', 'public');
const blogIndex = fs.readFileSync(path.join(publicDir, 'blog.html'), 'utf8');
const article = fs.readFileSync(
  path.join(publicDir, 'blog', 'your-ai-assistant-lives-in-the-wrong-place.html'),
  'utf8',
);

describe('static blog pages', () => {
  it('links the first article from the blog index', () => {
    expect(blogIndex).toContain('href="/blog/your-ai-assistant-lives-in-the-wrong-place"');
    expect(blogIndex).toContain('Your AI Assistant Lives in the Wrong Place');
  });

  it('has canonical and social metadata on the article', () => {
    const canonical = 'https://getomnikey.com/blog/your-ai-assistant-lives-in-the-wrong-place';
    expect(article).toContain(`<link rel="canonical" href="${canonical}"`);
    expect(article).toContain(`<meta property="og:url" content="${canonical}"`);
    expect(article).toContain('"@type":"BlogPosting"');
  });

  it('links Blog from every primary website page', () => {
    for (const file of ['index.html', 'docs.html', 'changelog.html']) {
      expect(fs.readFileSync(path.join(publicDir, file), 'utf8')).toContain('href="/blog"');
    }
  });

  it('includes the blog and article in the sitemap', () => {
    const sitemap = fs.readFileSync(path.join(publicDir, 'sitemap.xml'), 'utf8');
    expect(sitemap).toContain('<loc>https://getomnikey.com/blog</loc>');
    expect(sitemap).toContain(
      `<loc>${'https://getomnikey.com/blog/your-ai-assistant-lives-in-the-wrong-place'}</loc>`,
    );
  });

  it('publishes the OmniAgent article with canonical metadata and five example workflows', () => {
    const slug = 'i-gave-my-keyboard-shortcut-a-terminal-and-a-browser';
    const page = fs.readFileSync(path.join(publicDir, 'blog', `${slug}.html`), 'utf8');
    expect(blogIndex).toContain(`href="/blog/${slug}"`);
    expect(page).toContain(`<link rel="canonical" href="https://getomnikey.com/blog/${slug}"`);
    expect(page).toContain('I Gave My Keyboard Shortcut a Terminal and a Browser');
    for (const heading of [
      'Audit your own codebase',
      'Summarise a pull request',
      'Triage a Slack thread',
      'Ask your database a question',
      'Pull numbers off an internal dashboard',
    ]) {
      expect(page).toContain(heading);
    }
    expect(page).toContain('example prompts, not benchmark results');
    expect(page).not.toContain('Terminal access is off until you enable it');
  });

  it('includes the OmniAgent article in discovery and changelog surfaces', () => {
    const url = '/blog/i-gave-my-keyboard-shortcut-a-terminal-and-a-browser';
    const sitemap = fs.readFileSync(path.join(publicDir, 'sitemap.xml'), 'utf8');
    expect(sitemap).toContain(`<loc>https://getomnikey.com${url}</loc>`);
    expect(fs.readFileSync(path.join(publicDir, 'changelog.html'), 'utf8')).toContain(
      `href="${url}"`,
    );
    expect(fs.readFileSync(path.join(publicDir, 'changelog.xml'), 'utf8')).toContain(
      `<link>https://getomnikey.com${url}</link>`,
    );
  });

  it('publishes the exact Google Docs article with all four original screenshots', () => {
    const slug = 'a-desktop-agent-built-around-your-work';
    const page = fs.readFileSync(path.join(publicDir, 'blog', `${slug}.html`), 'utf8');
    expect(blogIndex).toContain(`href="/blog/${slug}"`);
    expect(page).toContain(`href="https://getomnikey.com/blog/${slug}"`);
    expect(page.match(/<figure class="blog-figure">/g)).toHaveLength(4);
    const intro =
      'How I use omniAgent to gather context, coordinate Claude CLI agents, and build workflows around my own instructions.';
    const prose = page.split('<div class="blog-prose">')[1].split('<aside class="blog-cta">')[0];
    expect(prose).not.toContain(intro);
    expect(page).toContain(`<p class="blog-dek">${intro}</p>`);

    expect(page).toContain('cloud model');
    expect(page).toContain('One Desktop Agent. My Tools. A Fleet When I Need It.');
    expect(page).toContain('One agent to coordinate the work');
    expect(page).toContain('at most four worker Claude sessions');
    expect(page.replace(/\r\n/g, '\n')).toContain(
      '<pre><code>omnikey mcp add\nomnikey mcp list</code></pre>',
    );
    expect(page.replace(/\r\n/g, '\n')).toContain(
      '<pre><code>omnikey skills add\nomnikey skills list</code></pre>',
    );
    expect(fs.readFileSync(path.join(publicDir, 'sitemap.xml'), 'utf8')).toContain(slug);
    const home = fs.readFileSync(path.join(publicDir, 'index.html'), 'utf8');
    expect(home).toContain('id="agent-title"');
    expect(home).toContain('chat-workspace.webp');
  });

  it('presents desktop chat rather than keyword invocation as the agent workflow', () => {
    const home = fs.readFileSync(path.join(publicDir, 'index.html'), 'utf8');
    const section = home.split('id="omniagent"')[1].split('</section>')[0];
    expect(section).toContain('Desktop chat workflow');
    expect(section).toContain('Describe your task');
    expect(section).toContain('Follow the progress');
    expect(section).toContain('Review and follow up');
    expect(section).not.toContain('@omniAgent');
    expect(section).not.toContain('Invoke from any screen');
    expect(home).toContain('Work with OmniAgent Chat');
  });

  it('provides an indexable Agent page and shared navigation on reading pages', () => {
    const agent = fs.readFileSync(path.join(publicDir, 'agent.html'), 'utf8');
    expect(agent).toContain('href="https://getomnikey.com/agent"');
    expect(agent).toContain('chat-workspace.webp');
    expect(agent).toContain('mcp-integrations.webp');
    expect(agent).toContain('aria-current="page"');
    for (const file of ['index.html', 'docs.html', 'blog.html', 'changelog.html']) {
      const page = fs.readFileSync(path.join(publicDir, file), 'utf8');
      expect(page).toContain('href="/agent"');
      expect(page).toContain('href="/shell.css"');
    }
    const notFound = fs.readFileSync(path.join(publicDir, '404.html'), 'utf8');
    expect(notFound).toContain('href="/style.css"');
    expect(notFound).toContain('href="/shell.css"');
    expect(fs.readFileSync(path.join(publicDir, 'sitemap.xml'), 'utf8')).toContain(
      'https://getomnikey.com/agent',
    );
  });

  it('navigates to real routes and download endpoints instead of landing-page sections', () => {
    const pages = ['index.html', 'agent.html', 'docs.html', 'blog.html', 'changelog.html'].map(
      (file) => fs.readFileSync(path.join(publicDir, file), 'utf8'),
    );
    for (const page of pages) {
      // docs.html keeps its own in-page reference anchors (#getting-started, ...); only its nav changes.
      if (!page.includes('class="docs-sidebar"')) {
        expect(page).not.toMatch(/href="\/?#(download|getting-started|demo)"/);
      }
      expect(page).not.toContain('href="/#');
      expect(page).not.toContain('>Get started</a>');
      expect(page).toContain('href="/macos/download" class="nav-download" data-platform-download');
      expect(page).toContain(
        'href="/macos/download" class="mobile-menu-download">Download for macOS',
      );
      expect(page).toContain('href="/windows/installer" class="mobile-menu-download');
      expect(page).not.toContain('href="/windows/download"');
    }
    const picker = fs.readFileSync(path.join(publicDir, 'app.js'), 'utf8');
    const options = picker.match(/<div class="download-dialog-options">([\s\S]*?)<\/div>/)?.[1];
    expect(options).toContain('<a href="/windows/installer">');
    expect(picker).not.toContain('/windows/download');
    for (const page of [pages[0], pages[2]]) {
      expect(page).not.toContain('Portable ZIP');
    }
    expect(pages[1]).not.toContain('href="#omniagent"');
    const home = pages[0];
    expect(home).toContain('<a href="/agent" class="btn btn-secondary">See it in action</a>');
    const css = fs.readFileSync(path.join(publicDir, 'style.css'), 'utf8');
    expect(css).not.toContain('scroll-behavior: smooth');
  });

  it('scopes the dark editorial reading layout to documentation', () => {
    const docs = fs.readFileSync(path.join(publicDir, 'docs.html'), 'utf8');
    expect(docs).toContain('class="docs-paper"');
    expect(docs).toContain('href="/docs-paper.css?v=code-copy-2"');
    for (const file of ['index.html', 'agent.html', 'blog.html']) {
      expect(fs.readFileSync(path.join(publicDir, file), 'utf8')).not.toContain(
        'href="/docs-paper.css"',
      );
    }
  });

  it('loads the dark-only initializer before styles on every public page', () => {
    for (const file of [
      'index.html',
      'agent.html',
      'docs.html',
      'blog.html',
      'changelog.html',
      '404.html',
      'blog/a-desktop-agent-built-around-your-work.html',
    ]) {
      const page = fs.readFileSync(path.join(publicDir, file), 'utf8');
      expect(page).toContain('src="/theme.js"');
      expect(page).toContain('href="/theme.css"');
      expect(page).toContain('<meta name="theme-color" content="#101114" />');
      expect(page.indexOf('src="/theme.js"')).toBeLessThan(page.indexOf('rel="stylesheet"'));
    }
  });

  it('removes theme selection and light-only styles', () => {
    const script = fs.readFileSync(path.join(publicDir, 'theme.js'), 'utf8');
    expect(script).toContain("dataset.theme = 'dark'");
    expect(script).not.toMatch(/localStorage|matchMedia|createElement|addEventListener/);
    for (const file of ['theme.css', 'docs-paper.css']) {
      const css = fs.readFileSync(path.join(publicDir, file), 'utf8');
      expect(css).not.toMatch(/data-theme=['"]light|theme-switch|theme-control/);
    }
  });

  it('keeps homepage platform metadata separate from the Agent result-card styling', () => {
    const home = fs.readFileSync(path.join(publicDir, 'index.html'), 'utf8');
    expect(home).toContain('class="hero-platforms" role="list"');
    expect(home).toContain('<li>macOS 13+</li>');
    expect(home).toContain('<li>Windows 10/11 x64</li>');
    expect(home).toContain('<li>Free to use</li>');
    expect(home).not.toContain('class="hero-note"');
  });
});
