// Runs before the page is drawn, so a chosen theme doesn't flash.
try {
  const chosen = localStorage.getItem('theme');
  if (chosen === 'light' || chosen === 'dark') document.documentElement.dataset.theme = chosen;
} catch { /* storage is blocked: follow the system */ }
