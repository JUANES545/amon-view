'use strict';
const sets = {
  d1: ['journal1','files','notes'],
  d2: ['journal3','posters','music'],
  d3: ['journal2','music','notes']
};
const desks = document.querySelectorAll('[data-desk]');
const windows = document.querySelector('.windows');
const landscape = document.querySelector('.landscape');
const overview = document.querySelector('[data-demo]');
const base = new URL(overview.href);

for (const desk of desks) {
  desk.addEventListener('click', event => {
    if (event.button || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    if (desk.hasAttribute('aria-current')) return;
    desks.forEach(item => item.removeAttribute('aria-current'));
    desk.setAttribute('aria-current', 'true');
    landscape.src = desk.querySelector('img').src;
    base.searchParams.set('desk', desk.dataset.desk);
    overview.href = base.href;
    const links = sets[desk.dataset.desk].map(app => {
      const url = new URL(base);
      url.searchParams.set('app', app);
      url.hash = 'window';
      const link = windows.firstElementChild.cloneNode(true);
      link.href = url.href;
      link.querySelector('img').src = new URL(`assets/${app}.webp`, base).href;
      link.querySelector('span').textContent = sampleTitle(app, document.documentElement.lang);
      return link;
    });
    windows.classList.add('changed');
    windows.replaceChildren(...links);
  });
}
