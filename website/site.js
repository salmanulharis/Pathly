'use strict';
const REPO = 'salmanulharis/Pathly';

// Theme: follows Windows until the visitor chooses.
const root = document.documentElement;
const system = matchMedia('(prefers-color-scheme: dark)');
const themeButton = document.getElementById('theme');
const isDark = () => (root.dataset.theme ?? (system.matches ? 'dark' : 'light')) === 'dark';
function nameTheme() {
  themeButton.textContent = isDark() ? 'Light' : 'Dark';
  themeButton.setAttribute('aria-label', `Switch to the ${isDark() ? 'light' : 'dark'} theme`);
}
themeButton.hidden = false;
themeButton.addEventListener('click', () => {
  root.dataset.theme = isDark() ? 'light' : 'dark';
  try { localStorage.setItem('theme', root.dataset.theme); } catch { /* only for this visit then */ }
  nameTheme();
});
system.addEventListener('change', nameTheme);
nameTheme();

// The tour: without this script all its pictures are simply shown one below the other.
const list = document.getElementById('tabs');
const panels = [...document.querySelectorAll('.panel')];
const tabs = [...list.children].map((link, i) => {
  const tab = document.createElement('button');
  tab.type = 'button';
  tab.textContent = link.textContent;
  tab.id = `tab-${panels[i].id}`;
  tab.setAttribute('role', 'tab');
  tab.setAttribute('aria-controls', panels[i].id);
  panels[i].setAttribute('role', 'tabpanel');
  panels[i].setAttribute('aria-labelledby', tab.id);
  link.replaceWith(tab);
  return tab;
});
function show(index, focus) {
  tabs.forEach((tab, i) => {
    tab.setAttribute('aria-selected', i === index);
    tab.tabIndex = i === index ? 0 : -1;
    panels[i].hidden = i !== index;
  });
  if (focus) tabs[index].focus();
}
list.setAttribute('role', 'tablist');
list.setAttribute('aria-label', 'Steps');
tabs.forEach((tab, i) => tab.addEventListener('click', () => show(i)));
list.addEventListener('keydown', e => {
  const now = tabs.indexOf(document.activeElement);
  const next = { ArrowRight: now + 1, ArrowLeft: now - 1, Home: 0, End: tabs.length - 1 }[e.key];
  if (next === undefined) return;
  e.preventDefault();
  show((next + tabs.length) % tabs.length, true);
});
show(Math.max(0, panels.findIndex(p => '#' + p.id === location.hash)));

// Downloads: a published release with every expected file. A stable release is preferred over a pre-release.
const rows = [...document.querySelectorAll('[data-kind]')];
const status = document.getElementById('download-status');
function link(href, text) {
  const a = document.createElement('a');
  a.href = href;
  a.textContent = text;
  return a;
}
async function findRelease() {
  // The list, not /releases/latest: that one answers with an error while there is no release.
  const answer = await fetch(`https://api.github.com/repos/${REPO}/releases?per_page=20`, { headers: { Accept: 'application/vnd.github+json' } });
  if (!answer.ok) throw new Error(answer.status);
  let best = null;
  for (const release of await answer.json()) {
    if (release.draft) continue;
    const version = release.tag_name.replace(/^v/, '');
    const base = `https://github.com/${REPO}/releases/download/${encodeURIComponent(release.tag_name)}/`;
    const find = name => release.assets.find(a => a.name === name && a.state === 'uploaded' && a.browser_download_url === base + name);
    const files = rows.map(row => find(`Pathly-${version}-${row.dataset.kind}`));
    const sums = find('SHA256SUMS.txt');
    if (sums && files.every(Boolean)) {
      const hit = { version, files, sums, prerelease: release.prerelease, notes: `https://github.com/${REPO}/releases/tag/${encodeURIComponent(release.tag_name)}` };
      if (!release.prerelease) return hit;
      if (!best) best = hit;
    }
  }
  return best;
}
findRelease().then(release => {
  if (!release) return;
  const size = file => `${(file.size / 1048576).toFixed(file.size < 10485760 ? 1 : 0)} MB`;
  rows.forEach((row, i) => {
    const button = link(release.files[i].browser_download_url, `Download, ${size(release.files[i])}`);
    button.className = 'button';
    button.setAttribute('aria-label', `Download ${row.querySelector('th').textContent}, ${size(release.files[i])}`);
    row.querySelector('.get').replaceChildren(button);
  });
  const label = release.prerelease ? `${release.version} Beta` : release.version;
  status.replaceChildren(`The current version is ${label}. `, link(release.notes, 'Release notes'), ' and ', link(release.sums.browser_download_url, 'checksums'), '.');
  const main = document.getElementById('hero-main');
  main.href = '#download';
  main.textContent = release.prerelease ? `Download ${label}` : 'Download for Windows';
  document.getElementById('hero-note').textContent = release.prerelease
    ? 'Beta. Not fully tested on USB, external and network drives. Use Copy there, not Move, and keep backups.'
    : `Version ${release.version}, free, for 64-bit Windows.`;
}).catch(() => {
  // Don't claim that there is no download when that isn't known.
  status.replaceChildren('Couldn’t ask GitHub for the current version. ', link(`https://github.com/${REPO}/releases`, 'See the releases on GitHub'), '.');
  rows.forEach(row => { row.querySelector('.get').textContent = 'See GitHub'; });
  document.getElementById('hero-note').textContent = '';
});
