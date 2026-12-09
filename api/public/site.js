// Keep the main Agent-page download appropriate for the visitor's platform.
const download = document.getElementById('platform-download');
if (download && /windows/i.test(navigator.userAgent)) download.href = '/windows/download';
