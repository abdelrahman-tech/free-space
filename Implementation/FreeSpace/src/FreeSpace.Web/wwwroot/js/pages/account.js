import { h, mount } from '../core/dom.js';
import { permissionLabel, userTypeLabel } from '../core/format.js';
import { validatePassword } from '../core/validate.js';
import { endpoints, startPage } from '../layout.js';
import { formBanner, showClientErrors, showServerError, textField, withBusy } from '../ui.js';

const TITLES = { doctor: 'Doctor', teachingAssistant: 'Teaching assistant' };

function profileRow(label, value) {
  return value ? [h('dt', null, label), h('dd', null, h('bdi', null, value))] : [];
}

startPage({
  title: 'Account',
  render({ user, main }) {
    const current = textField({ label: 'Current password', name: 'currentPassword', type: 'password', autocomplete: 'current-password', required: true, maxLength: 128 });
    const next = textField({ label: 'New password', name: 'newPassword', type: 'password', autocomplete: 'new-password', required: true, maxLength: 128, hint: 'At least 8 characters. A short phrase of several words works well.' });
    const confirm = textField({ label: 'Repeat the new password', name: 'confirmPassword', type: 'password', autocomplete: 'new-password', required: true, maxLength: 128 });
    const banner = formBanner();
    const submit = h('button', { type: 'submit', class: 'btn btn-primary' }, 'Change password');

    async function onSubmit(event) {
      event.preventDefault();
      banner.hide();
      const valid = showClientErrors({
        currentPassword: current.value ? '' : 'Enter your current password.',
        newPassword: validatePassword(next.value, 'New password') ?? (next.value === current.value ? 'Choose a password different from the current one.' : ''),
        confirmPassword: confirm.value === next.value ? '' : 'The two passwords do not match.',
      }, { currentPassword: current, newPassword: next, confirmPassword: confirm });
      if (!valid) return;
      await withBusy(submit, async () => {
        try {
          await endpoints.auth.changePassword({ currentPassword: current.value, newPassword: next.value });
          location.replace('/index.html?changed=1'); // the server ended every session, including this one
        } catch (error) {
          current.value = '';
          showServerError(error, { currentPassword: current, newPassword: next }, banner);
        }
      });
    }

    mount(main,
      h('div', { class: 'page-head' }, h('div', null, h('h1', null, 'Your account'))),
      h('section', { class: 'card stack', aria: { label: 'Profile' } },
        h('h2', null, 'Profile'),
        h('dl', { class: 'definition-list' },
          profileRow('Name', user.fullName), profileRow('Username', user.username), profileRow('Email', user.email),
          profileRow('Account type', userTypeLabel(user.userType)), profileRow('Title', TITLES[user.title] ?? ''),
          profileRow('Employee ID', user.employeeId), profileRow('Department', user.department), profileRow('Office', user.office),
          h('dt', null, 'You can'),
          h('dd', null, h('ul', { class: 'chip-list', role: 'list' }, user.permissions.map((code) => h('li', { class: 'chip', role: 'listitem' }, permissionLabel(code))))))),
      h('section', { class: 'card stack', aria: { label: 'Change password' } },
        h('h2', null, 'Change password'),
        h('p', { class: 'muted' }, 'You will be signed out everywhere and asked to sign in again with the new password.'),
        h('form', { class: 'stack', novalidate: true, on: { submit: onSubmit } },
          banner.element,
          h('div', { class: 'form-grid' }, current.element, next.element, confirm.element),
          h('div', { class: 'form-actions' }, submit))));
  },
});
