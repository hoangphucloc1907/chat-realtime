// Sets the chosen theme before the first paint. A file of its own, because the CSP allows no inline scripts.
// The key, the values and the bar of an installed app are those of src/shared/theme.ts.
try {
  const theme = localStorage.getItem('chat-core.theme');
  if (theme === 'light' || theme === 'dark') {
    document.documentElement.dataset.theme = theme;
    for (const bar of document.querySelectorAll('meta[name="theme-color"]')) {
      bar.media = bar.dataset.theme === theme ? 'all' : 'not all';
    }
  }
} catch {
  // Storage is blocked: the page follows the system.
}
