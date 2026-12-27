(() => {
  const indicator = document.querySelector('#server-online');
  const count = indicator.querySelector('strong');
  const endpoint = new URL('https://raw.githubusercontent.com/gomazz-rp/gomazz-rp.github.io/server-status/status.json');
  const fallback = new URL('https://api.github.com/repos/gomazz-rp/gomazz-rp.github.io/contents/status.json?ref=server-status');
  const refreshMs = 60_000;
  const maxAgeMs = 15 * refreshMs;
  let last = null;
  let lastFallback = 0;
  let refreshing = false;

  function render(text, checkedAt, fresh) {
    if (count.textContent !== text) count.textContent = text;
    indicator.toggleAttribute('data-available', Boolean(fresh));
    indicator.title = checkedAt
      ? (fresh ? 'Замер: ' : 'Последний замер (устарел): ') + checkedAt.toLocaleString('ru-RU', { day: 'numeric', month: 'numeric', hour: '2-digit', minute: '2-digit' })
      : '';
  }

  async function read(url, headers = {}) {
    url.searchParams.set('minute', Math.floor(Date.now() / refreshMs));
    const response = await fetch(url, { headers, cache: 'no-store', signal: AbortSignal.timeout(6_000) });
    if (!response.ok) throw new Error('Status unavailable');
    const { players, limit, checkedAt } = await response.json();
    const timestamp = new Date(checkedAt);
    const age = Date.now() - timestamp.getTime();
    if (!(age >= -refreshMs) || !Number.isInteger(players) || !Number.isInteger(limit) || limit <= 0 || players < 0 || players > limit) {
      throw new Error('Invalid status');
    }
    if (!last || timestamp >= last.timestamp) last = { players, limit, timestamp };
  }

  async function refresh() {
    if (refreshing) return;
    refreshing = true;
    try {
      try { await read(endpoint); } catch {}
      if ((!last || Date.now() - last.timestamp > maxAgeMs) && Date.now() - lastFallback >= 2 * refreshMs) {
        lastFallback = Date.now();
        try { await read(fallback, { Accept: 'application/vnd.github.raw+json' }); } catch {}
      }
      if (last && Date.now() - last.timestamp <= maxAgeMs) {
        render(last.players + ' / ' + last.limit, last.timestamp, true);
      } else if (last && Date.now() - last.timestamp <= 24 * 60 * refreshMs) {
        render(last.players + ' / ' + last.limit + ' (устар.)', last.timestamp, false);
      } else {
        render('нет данных', null, false);
      }
    } finally { refreshing = false; }
  }

  refresh();
  window.setInterval(refresh, refreshMs);
})();
