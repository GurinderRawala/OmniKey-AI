/* Shared code block UI. Original <pre><code> remains readable without JavaScript. */
(function () {
  const copyIcon =
    '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.7" aria-hidden="true"><rect x="8" y="8" width="12" height="12" rx="2"/><path d="M16 8V5a2 2 0 0 0-2-2H5a2 2 0 0 0-2 2v9a2 2 0 0 0 2 2h3"/></svg>';
  const checkIcon =
    '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.9" aria-hidden="true"><path d="m5 12 4 4L19 6"/></svg>';
  document.querySelectorAll('pre').forEach((pre) => {
    const code = pre.querySelector('code');
    if (!code || pre.classList.contains('code-copy')) return;
    pre.classList.add('code-copy');
    code.tabIndex = 0;
    code.setAttribute('role', 'region');
    code.setAttribute('aria-label', 'Code example; scroll horizontally for long lines');
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'copy-btn';
    button.innerHTML = copyIcon;
    button.setAttribute('aria-label', 'Copy code');
    button.title = 'Copy code';
    const status = document.createElement('span');
    status.className = 'code-copy-status';
    status.setAttribute('role', 'status');
    status.setAttribute('aria-live', 'polite');
    pre.append(button, status);
    let timer;
    function feedback(success) {
      clearTimeout(timer);
      button.innerHTML = success ? checkIcon : copyIcon;
      button.dataset.state = success ? 'copied' : 'error';
      button.setAttribute(
        'aria-label',
        success ? 'Code copied' : 'Copy failed; select code and copy manually',
      );
      button.title = success ? 'Copied!' : 'Select code and copy manually';
      status.textContent = success
        ? 'Code copied to clipboard.'
        : 'Could not copy. Select the code and copy it manually.';
      if (!success) {
        const range = document.createRange();
        range.selectNodeContents(code);
        const selection = window.getSelection();
        selection?.removeAllRanges();
        selection?.addRange(range);
        code.focus({ preventScroll: true });
      }
      timer = setTimeout(() => {
        button.innerHTML = copyIcon;
        delete button.dataset.state;
        button.setAttribute('aria-label', 'Copy code');
        button.title = 'Copy code';
        status.textContent = '';
      }, 2000);
    }
    button.addEventListener('click', () => {
      const text = code.textContent;
      try {
        if (!window.OmniClipboardCopy) throw new Error('Clipboard helper unavailable');
        window.OmniClipboardCopy(text).then(
          () => feedback(true),
          () => feedback(false),
        );
      } catch {
        feedback(false);
      }
    });
  });
})();
