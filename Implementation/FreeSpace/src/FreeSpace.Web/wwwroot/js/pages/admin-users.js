import { h, mount } from '../core/dom.js';
import { permissionLabel, userTypeLabel } from '../core/format.js';
import { Permission } from '../core/session.js';
import { validatePassword, validateUserForm } from '../core/validate.js';
import { endpoints, startPage } from '../layout.js';
import {
  button, checkboxField, confirmDialog, describeError, emptyState, notice, openFormDialog, pill, selectField, textField, toast, withBusy,
} from '../ui.js';

const TITLE_OPTIONS = [{ value: 'doctor', label: 'Doctor' }, { value: 'teachingAssistant', label: 'Teaching assistant' }];

function openCreateDialog(onSaved) {
  const userType = selectField({ label: 'Account type', name: 'userType', options: [{ value: 'instructor', label: 'Instructor' }, { value: 'admin', label: 'Administrator' }] });
  const fullName = textField({ label: 'Full name', name: 'fullName', required: true, maxLength: 150 });
  const username = textField({ label: 'Username', name: 'username', required: true, maxLength: 64, autocomplete: 'off', hint: 'Letters, digits, dot, underscore or hyphen.' });
  const email = textField({ label: 'Email (optional)', name: 'email', type: 'email', maxLength: 254, autocomplete: 'off' });
  const password = textField({ label: 'First password', name: 'password', type: 'password', required: true, maxLength: 128, autocomplete: 'new-password', hint: 'At least 8 characters. They can change it after signing in.' });
  const employeeId = textField({ label: 'Employee ID', name: 'employeeId', required: true, maxLength: 32 });
  const title = selectField({ label: 'Title', name: 'title', options: TITLE_OPTIONS });
  const department = textField({ label: 'Department (optional)', name: 'department', maxLength: 100 });
  const office = textField({ label: 'Office (optional)', name: 'office', maxLength: 100 });

  const syncTypeFields = () => {
    const instructor = userType.value === 'instructor';
    for (const field of [employeeId, title, department]) field.element.hidden = !instructor;
    office.element.hidden = instructor;
  };
  userType.control.addEventListener('change', syncTypeFields);
  syncTypeFields();

  const read = () => ({
    userType: userType.value, username: username.value, fullName: fullName.value, email: email.value, password: password.value,
    employeeId: employeeId.value, title: title.value, department: department.value, office: office.value,
  });
  return openFormDialog({
    title: 'New user',
    fields: { userType, fullName, username, email, password, employeeId, title, department, office },
    submitLabel: 'Create user',
    validate: () => validateUserForm(read(), { isCreate: true }),
    async submit() {
      const values = read();
      const instructor = values.userType === 'instructor';
      await endpoints.users.create({
        userType: values.userType, username: values.username.trim(), fullName: values.fullName.trim(), email: values.email.trim() || null, password: values.password,
        employeeId: instructor ? values.employeeId.trim() : null, title: instructor ? values.title : null,
        department: instructor ? values.department.trim() || null : null, office: instructor ? null : values.office.trim() || null,
      });
      toast('User created.', 'success');
    },
    onClose: (returnValue) => { if (returnValue === 'saved') onSaved(); },
  });
}

function openEditDialog(user, onSaved) {
  const fullName = textField({ label: 'Full name', name: 'fullName', value: user.fullName, required: true, maxLength: 150 });
  const email = textField({ label: 'Email (optional)', name: 'email', type: 'email', value: user.email ?? '', maxLength: 254 });
  return openFormDialog({
    title: `Edit ${user.username}`,
    fields: { fullName, email },
    validate: () => validateUserForm({ fullName: fullName.value, email: email.value }, { isCreate: false }),
    async submit() {
      await endpoints.users.update(user.id, { fullName: fullName.value.trim(), email: email.value.trim() || null });
      toast('User saved.', 'success');
    },
    onClose: (returnValue) => { if (returnValue === 'saved') onSaved(); },
  });
}

async function openPermissionsDialog(user, onSaved) {
  const available = await endpoints.users.permissions();
  const boxes = Object.fromEntries(available.map((permission) => [
    permission.code, checkboxField({ label: permissionLabel(permission.code), name: permission.code, checked: user.permissions.includes(permission.code) }),
  ]));
  const layout = h('fieldset', null,
    h('legend', null, `What ${user.fullName} can do`),
    h('div', { class: 'permission-list' }, Object.values(boxes).map((box) => box.element)),
    notice('warning', null, 'Changes apply on their next request. At least one active user must keep “Manage user accounts”.'));
  return openFormDialog({
    title: 'Permissions',
    fields: boxes,
    layout,
    async submit() {
      await endpoints.users.setPermissions(user.id, Object.entries(boxes).filter(([, box]) => box.checked).map(([code]) => code));
      toast('Permissions saved.', 'success');
    },
    onClose: (returnValue) => { if (returnValue === 'saved') onSaved(); },
  });
}

function openResetPasswordDialog(user) {
  const newPassword = textField({ label: 'New password', name: 'newPassword', type: 'password', required: true, maxLength: 128, autocomplete: 'new-password', hint: 'At least 8 characters.' });
  return openFormDialog({
    title: `Reset password for ${user.username}`,
    fields: { newPassword },
    submitLabel: 'Reset password',
    validate: () => ({ newPassword: validatePassword(newPassword.value, 'New password') ?? '' }),
    async submit() {
      await endpoints.users.resetPassword(user.id, newPassword.value);
      toast('Password reset. They are signed out everywhere.', 'success');
    },
  });
}

function userRow(user, currentUser, reload) {
  const isSelf = user.id === currentUser.id;
  const actions = [
    button({ label: 'Edit', small: true, onClick: () => openEditDialog(user, reload) }),
  ];
  const permissionsButton = button({ label: 'Permissions', small: true });
  permissionsButton.addEventListener('click', () => withBusy(permissionsButton, async () => {
    try { await openPermissionsDialog(user, reload); } catch (error) { toast(describeError(error), 'error'); }
  }));
  actions.push(permissionsButton, button({ label: 'Reset password', small: true, onClick: () => openResetPasswordDialog(user) }));

  if (user.isActive && !isSelf) {
    const deactivate = button({ label: 'Deactivate', small: true, variant: 'danger' });
    deactivate.addEventListener('click', async () => {
      const confirmed = await confirmDialog({ title: `Deactivate ${user.username}?`, message: 'They are signed out, checked out of any room, and their phones are revoked. Past usage stays in reports.', confirmLabel: 'Deactivate', danger: true });
      if (!confirmed) return;
      await withBusy(deactivate, async () => {
        try { await endpoints.users.deactivate(user.id); toast('User deactivated.', 'success'); await reload(); } catch (error) { toast(describeError(error), 'error'); }
      });
    });
    actions.push(deactivate);
  } else if (!user.isActive) {
    const activate = button({ label: 'Reactivate', small: true, variant: 'primary' });
    activate.addEventListener('click', () => withBusy(activate, async () => {
      try { await endpoints.users.activate(user.id); toast('User reactivated.', 'success'); await reload(); } catch (error) { toast(describeError(error), 'error'); }
    }));
    actions.push(activate);
  }

  return h('tr', { dataset: { userId: user.id } },
    h('td', { dataset: { label: 'Name' } }, h('strong', null, h('bdi', null, user.fullName)), isSelf ? ' (you)' : ''),
    h('td', { dataset: { label: 'Username' } }, user.username),
    h('td', { dataset: { label: 'Type' } }, userTypeLabel(user.userType)),
    h('td', { dataset: { label: 'Email' } }, user.email ?? '–'),
    h('td', { dataset: { label: 'Status' } }, user.isActive ? pill('available', 'Active') : pill('revoked', 'Deactivated')),
    h('td', { class: 'actions' }, h('div', { class: 'cluster cluster-grid' }, actions)));
}

startPage({
  title: 'Users',
  permission: Permission.manageUsers,
  async render({ user: currentUser, main }) {
    const filter = selectField({ label: 'Show', name: 'type', options: [{ value: '', label: 'Everyone' }, { value: 'instructor', label: 'Instructors' }, { value: 'admin', label: 'Administrators' }] });
    const listHost = h('div');

    async function load() {
      const users = await endpoints.users.list(filter.value || undefined);
      if (users.length === 0) { mount(listHost, emptyState('No users here', 'Nothing matches this filter.')); return; }
      const headings = ['Name', 'Username', 'Type', 'Email', 'Status', 'Actions'].map((heading) => h('th', { scope: 'col' }, heading === 'Actions' ? h('span', { class: 'visually-hidden' }, heading) : heading));
      mount(listHost, h('div', { class: 'table-wrap' }, h('table', { class: 'table-stack' },
        h('thead', null, h('tr', null, headings)),
        h('tbody', null, users.map((user) => userRow(user, currentUser, load))))));
    }

    filter.control.addEventListener('change', () => load().catch((error) => toast(describeError(error), 'error')));
    mount(main,
      h('div', { class: 'page-head' },
        h('div', null, h('h1', null, 'Users'), h('p', { class: 'muted' }, 'Create accounts, choose what each person can do, and deactivate people who leave.')),
        button({ label: 'New user', variant: 'primary', onClick: () => openCreateDialog(load) })),
      h('div', { class: 'card card-tight' }, h('div', { class: 'form-grid' }, filter.element)),
      listHost);
    await load();
  },
});
