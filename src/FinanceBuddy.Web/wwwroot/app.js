// Kleine Helfer für die am Server gerenderten Seiten. Alle Ereignisse hängen am Dokument, damit sie nach jedem Seitenwechsel gelten.
(() => {
  const narrow = matchMedia('(max-width: 900px)');
  const palette = () => document.getElementById('palette');

  function toggleSidebar() {
    const app = document.querySelector('.app');
    if (narrow.matches) {
      app.classList.toggle('is-open');
      return;
    }
    const closed = app.classList.toggle('is-collapsed');
    document.cookie = `sidebar=${closed ? 'closed' : 'open'}; path=/; max-age=31536000; samesite=lax`;
  }

  function toggleList() {
    const closed = document.querySelector('.app').classList.toggle('is-listless');
    document.cookie = `liste=${closed ? 'closed' : 'open'}; path=/; max-age=31536000; samesite=lax`;
  }

  function openPalette() {
    document.querySelector('.app').classList.remove('is-open');
    const dialog = palette();
    dialog.querySelector('input[name=q]').value = '';
    filterPalette();
    dialog.showModal();
  }

  function filterPalette() {
    const dialog = palette();
    const text = dialog.querySelector('input[name=q]').value.trim();
    for (const item of dialog.querySelectorAll('[data-target]'))
      item.hidden = !item.dataset.target.includes(text.toLowerCase());
    const search = dialog.querySelector('[data-search-entries]');
    search.hidden = !text;
    search.querySelector('span').textContent = `Umsätze mit „${text}“ suchen`;
  }

  document.addEventListener('click', e => {
    if (e.target.closest('[data-toggle-sidebar]')) toggleSidebar();
    if (e.target.closest('[data-toggle-list]')) toggleList();
    const filter = e.target.closest('[data-toggle-filter]');
    if (filter) filter.setAttribute('aria-expanded', filter.closest('form').classList.toggle('is-open'));
    if (e.target.closest('[data-open-palette]')) openPalette();
    if (e.target.closest('[data-search-entries]')) palette().querySelector('form').requestSubmit();
    if (e.target === palette() || e.target.closest('#palette a')) palette().close();
  });

  document.addEventListener('input', e => {
    if (e.target.closest('#palette')) filterPalette();
  });

  document.addEventListener('change', e => {
    e.target.closest('form[data-autosubmit]')?.requestSubmit();
  });

  // Leere Felder nicht in die Adresse schreiben.
  document.addEventListener('formdata', e => {
    if (e.target.method !== 'get') return;
    for (const [name, value] of [...e.formData]) if (value === '') e.formData.delete(name);
  });

  document.addEventListener('submit', e => {
    if (e.target.closest('#palette')) palette().close();
    const button = e.target.dataset.busy && e.target.querySelector('button');
    if (button) {
      button.querySelector('span').textContent = e.target.dataset.busy;
      setTimeout(() => { button.disabled = true; });
    }
  });

  document.addEventListener('keydown', e => {
    const key = e.key.toLowerCase();
    if ((e.metaKey || e.ctrlKey) && !e.altKey && !e.shiftKey && (key === 'k' || key === 'b')) {
      e.preventDefault();
      if (key === 'b') toggleSidebar();
      else if (palette().open) palette().close();
      else openPalette();
      return;
    }
    if (palette()?.open) {
      if (key !== 'arrowdown' && key !== 'arrowup') return;
      e.preventDefault();
      const stops = [palette().querySelector('input[name=q]'), ...palette().querySelectorAll('li:not([hidden]) > *')];
      const next = stops.indexOf(document.activeElement) + (key === 'arrowdown' ? 1 : -1);
      stops[(next + stops.length) % stops.length].focus();
    } else if (key === 'escape' && !/^(INPUT|SELECT)$/.test(e.target.tagName)) {
      if (document.querySelector('.app.is-open')) toggleSidebar();
      else document.querySelector('[data-close-detail]')?.click();
    }
  });
})();
