// Sets the chosen theme before the first paint. A file of its own, because the CSP allows no inline scripts.
// The key and the values are those of src/shared/theme.ts.
try {
  const theme = localStorage.getItem('chat-core.theme');
  if (theme === 'light' || theme === 'dark') document.documentElement.dataset.theme = theme;
} catch {
  // Storage is blocked: the page follows the system.
}
