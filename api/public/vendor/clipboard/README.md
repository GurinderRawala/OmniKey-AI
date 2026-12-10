# clipboard-copy 4.0.1

MIT · https://github.com/feross/clipboard-copy
Source: https://registry.npmjs.org/clipboard-copy/-/clipboard-copy-4.0.1.tgz
Verified npm SHA-512 integrity. Only adaptation: CommonJS export assigned to
window.OmniClipboardCopy for direct local browser loading (no bundler/CDN).
Unlike clipboard.js 2.0.11, failed execCommand calls reject rather than reporting
selected text as successful copying. Supports native Clipboard API and fallback.
