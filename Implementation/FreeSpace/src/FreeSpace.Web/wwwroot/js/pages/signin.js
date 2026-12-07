import { createApi, createEndpoints } from '../core/api.js';
import { h, mount } from '../core/dom.js';
import { homePathFor, safeNextPath } from '../core/session.js';
import { describeError, formBanner, notice, showClientErrors, textField, withBusy } from '../ui.js';

// This page is where a 401 leads, so it must not redirect on 401 itself.
const endpoints = createEndpoints(createApi());

const root = document.getElementById('app');
const params = new URLSearchParams(location.search);
const requestedPath = safeNextPath(params.get('next'), '');

async function currentUser() {
  try {
    return (await endpoints.auth.me()).user;
  } catch {
    return null;
  }
}

function buildForm() {
  const username = textField({ label: 'Username', name: 'username', autocomplete: 'username', required: true, maxLength: 64 });
  const password = textField({ label: 'Password', name: 'password', type: 'password', autocomplete: 'current-password', required: true, maxLength: 128 });
  const banner = formBanner();
  const submit = h('button', { type: 'submit', class: 'btn btn-primary btn-block' }, 'Sign in');
  let lockTimer = null;

  const lockFor = (seconds) => {
    let remaining = seconds;
    submit.disabled = true;
    const tick = () => {
      if (remaining <= 0) {
        submit.disabled = false;
        submit.textContent = 'Sign in';
        banner.hide();
        return;
      }
      submit.textContent = `Try again in ${remaining} s`;
      remaining -= 1;
      lockTimer = setTimeout(tick, 1000);
    };
    clearTimeout(lockTimer);
    tick();
  };

  async function onSubmit(event) {
    event.preventDefault();
    banner.hide();
    const valid = showClientErrors({
      username: username.value.trim() ? '' : 'Enter your username.',
      password: password.value ? '' : 'Enter your password.',
    }, { username, password });
    if (!valid) return;

    await withBusy(submit, async () => {
      try {
        const session = await endpoints.auth.login({ username: username.value.trim(), password: password.value });
        location.replace(requestedPath || homePathFor(session.user));
      } catch (error) {
        password.value = '';
        if (error.isRateLimited) {
          banner.show(`${error.message} Please wait before trying again.`);
          if (error.retryAfterSeconds) lockFor(error.retryAfterSeconds);
        } else {
          banner.show(describeError(error));
        }
        password.focus();
      }
    });
  }

  return h('form', { class: 'stack', novalidate: true, on: { submit: onSubmit } }, banner.element, username.element, password.element, submit);
}

const signedIn = await currentUser();
if (signedIn) {
  location.replace(requestedPath || homePathFor(signedIn));
} else {
  document.title = 'Sign in · Free Space';
  mount(root, h('main', { class: 'center-stage', id: 'main' },
    h('div', { class: 'card auth-card' },
      h('div', { class: 'auth-brand' },
        h('img', { src: '/img/logo.svg', alt: '', width: 72, height: 72 }),
        h('h1', null, 'Free Space'),
        h('p', { class: 'muted' }, 'Sign in to see which rooms are free right now.')),
      params.get('changed') === '1' ? notice('success', 'Password changed', 'Sign in again with your new password.') : null,
      buildForm())));
  root.querySelector('input')?.focus();
}
