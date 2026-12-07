// The page shell: session guard, header, navigation and sign-out. Every page calls startPage() once.

import { createApi, createEndpoints } from './core/api.js';
import { clear, h, mount } from './core/dom.js';
import { hasPermission, homePathFor, navItemsFor } from './core/session.js';
import { button, describeError, emptyState, linkButton, notice } from './ui.js';

export function redirectToSignIn() {
  const next = `${location.pathname}${location.search}`;
  location.replace(`/index.html?next=${encodeURIComponent(next)}`);
}

export const api = createApi({ onUnauthorized: redirectToSignIn });
export const endpoints = createEndpoints(api);

function buildHeader(user, currentPath) {
  const panelId = 'site-panel';
  const panel = h('div', { class: 'header-panel', id: panelId, hidden: true },
    h('nav', { class: 'site-nav', aria: { label: 'Main' } },
      navItemsFor(user).map((item) => h('a', { href: item.href, aria: { current: item.href === currentPath ? 'page' : undefined } }, item.label))),
    h('div', { class: 'user-box' },
      h('span', { class: 'user-name', dir: 'auto' }, user.fullName),
      button({ label: 'Sign out', variant: 'quiet', small: true, onClick: signOut })));
  const toggle = h('button', { type: 'button', class: 'menu-toggle', aria: { expanded: false, controls: panelId } }, 'Menu');
  toggle.addEventListener('click', () => {
    const opening = panel.hidden;
    panel.hidden = !opening;
    toggle.setAttribute('aria-expanded', String(opening));
  });
  // On wide screens the CSS shows the panel regardless; on phones it starts folded.
  return h('header', { class: 'app-header' },
    h('div', { class: 'container header-inner' },
      h('div', { class: 'header-top' },
        h('a', { class: 'brand', href: homePathFor(user) }, h('img', { class: 'brand-mark', src: '/img/logo.svg', alt: '', width: 40, height: 40 }), 'Free Space'),
        toggle),
      panel));
}

async function signOut() {
  try {
    await endpoints.auth.logout();
  } finally {
    location.replace('/index.html');
  }
}

/**
 * Loads the session, builds the shell and hands the main element to render().
 * @param {{title: string, permission?: string | null, render: (context: {user: object, main: HTMLElement}) => Promise<void> | void}} options
 */
export async function startPage({ title, permission = null, render }) {
  const root = document.getElementById('app');
  document.title = `${title} · Free Space`;
  let session;
  try {
    session = await endpoints.auth.me();
  } catch (error) {
    if (error.isUnauthorized) return; // onUnauthorized is already redirecting to the sign-in page
    mount(root, h('div', { class: 'center-stage' }, h('div', { class: 'card auth-card' },
      notice('error', 'Cannot load this page', describeError(error)),
      button({ label: 'Try again', variant: 'primary', onClick: () => location.reload() }))));
    return;
  }

  const { user } = session;
  const main = h('main', { id: 'main', class: 'container page', tabindex: -1 });
  mount(root,
    h('a', { class: 'skip-link', href: '#main' }, 'Skip to content'),
    buildHeader(user, location.pathname),
    main,
    h('footer', { class: 'app-footer container' }, 'Free Space · live room availability'));

  if (permission !== null && !hasPermission(user, permission)) {
    mount(main, emptyState('You do not have access to this page', 'Ask an administrator if you need it.', linkButton({ label: 'Go to your home page', href: homePathFor(user), variant: 'primary' })));
    return;
  }
  try {
    await render({ user, main });
  } catch (error) {
    if (error.isUnauthorized) return;
    mount(main, notice('error', 'Something went wrong', describeError(error)), button({ label: 'Reload', variant: 'primary', onClick: () => location.reload() }));
  }
}
