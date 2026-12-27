(() => {
  const indicator = document.querySelector('#server-online');
  const count = indicator.querySelector('strong');
  const endpoint = new URL('https://raw.githubusercontent.com/gomazz-rp/gomazz-rp.github.io/server-status/status.json');
  const refreshMs = 60_000;
  const maxAgeMs = 15 * refreshMs;

  function render(text, checkedAt) {
    if (count.textContent !== text) count.textContent = text;
    indicator.toggleAttribute('data-available', Boolean(checkedAt));
    indicator.title = checkedAt
      ? 'Замер в ' + checkedAt.toLocaleTimeString('ru-RU', { hour: '2-digit', minute: '2-digit' })
      : '';
  }

  async function refresh() {
    try {
      endpoint.searchParams.set('minute', Math.floor(Date.now() / refreshMs));
      const response = await fetch(endpoint, { signal: AbortSignal.timeout(6_000) });
      if (!response.ok) throw new Error('Status unavailable');
      const { players, limit, checkedAt } = await response.json();
      const timestamp = new Date(checkedAt);
      const age = Date.now() - timestamp.getTime();
      if (
        !(age >= -refreshMs && age <= maxAgeMs) ||
        !Number.isInteger(players) || !Number.isInteger(limit) ||
        limit <= 0 || players < 0 || players > limit
      ) {
        throw new Error('Invalid or stale status');
      }
      render(players + ' / ' + limit, timestamp);
    } catch {
      render('нет данных');
    }
  }

  refresh();
  window.setInterval(refresh, refreshMs);
})();
