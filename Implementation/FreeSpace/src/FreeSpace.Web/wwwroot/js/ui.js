// Reusable building blocks shared by every page. All of them build DOM through h(), so no text is ever parsed as markup.

import { ApiError } from './core/api.js';
import { h } from './core/dom.js';

let identifierCounter = 0;
const nextIdentifier = (prefix) => `${prefix}-${(identifierCounter += 1)}`;

export function button({ label, variant = 'secondary', small = false, type = 'button', onClick, disabled = false, ariaLabel }) {
  return h('button', {
    type, disabled, class: ['btn', `btn-${variant}`, small && 'btn-small'], aria: { label: ariaLabel }, on: onClick ? { click: onClick } : undefined,
  }, label);
}

export function linkButton({ label, href, variant = 'secondary', small = false }) {
  return h('a', { href, class: ['btn', `btn-${variant}`, small && 'btn-small'] }, label);
}

/** Disables a control while an async action runs, so a double tap cannot submit twice. */
export async function withBusy(control, task) {
  if (control.getAttribute('aria-busy') === 'true') return undefined;
  control.setAttribute('aria-busy', 'true');
  control.disabled = true;
  try {
    return await task();
  } finally {
    control.removeAttribute('aria-busy');
    control.disabled = false;
  }
}

export const pill = (kind, text) => h('span', { class: ['pill', `pill-${kind}`] }, text);

export function notice(kind, title, message) {
  return h('div', { class: ['notice', kind ? `notice-${kind}` : false], role: kind === 'error' ? 'alert' : 'status' },
    title ? h('strong', null, title) : null, message ?? null);
}

export function emptyState(title, message, action) {
  return h('div', { class: 'empty-state' }, h('h2', null, title), message ? h('p', null, message) : null, action ?? null);
}

export function describeError(error) {
  if (error instanceof ApiError) return error.message;
  if (error instanceof Error && error.message) return error.message;
  return 'Something went wrong. Please try again.';
}

// ---- form fields ------------------------------------------------------------------------------------------------------

function buildField({ label, hint, labelFor, control }) {
  const errorId = nextIdentifier('error');
  const hintId = hint ? nextIdentifier('hint') : null;
  const errorElement = h('p', { class: 'field-error', id: errorId, aria: { live: 'polite' } });
  const describedBy = [hintId, errorId].filter(Boolean).join(' ');
  control.setAttribute('aria-describedby', describedBy);
  const element = h('div', { class: 'field' },
    h('label', { for: labelFor }, label),
    control,
    hint ? h('p', { class: 'field-hint', id: hintId }, hint) : null,
    errorElement);
  return {
    element,
    control,
    setError(message) {
      errorElement.textContent = message ?? '';
      if (message) control.setAttribute('aria-invalid', 'true');
      else control.removeAttribute('aria-invalid');
    },
    clearError() { this.setError(''); },
    focus() { control.focus(); },
  };
}

/** @returns {{element: HTMLElement, control: HTMLInputElement, value: string, setError(message: string): void, clearError(): void, focus(): void}} */
export function textField({ label, name, type = 'text', value = '', required = false, hint, autocomplete, inputMode, maxLength, min, max, step, placeholder, readOnly = false }) {
  const inputId = nextIdentifier('field');
  const control = h('input', {
    id: inputId, name, type, value, required, autocomplete, inputmode: inputMode, maxlength: maxLength, min, max, step, placeholder, readonly: readOnly,
    autocapitalize: type === 'text' ? 'off' : undefined, spellcheck: 'false',
  });
  const field = buildField({ label, hint, labelFor: inputId, control });
  return Object.defineProperty(field, 'value', { get: () => control.value, set: (next) => { control.value = next; }, enumerable: true });
}

export function selectField({ label, name, options, value = '', required = false, hint, disabled = false }) {
  const selectId = nextIdentifier('field');
  const control = h('select', { id: selectId, name, required, disabled },
    options.map((option) => h('option', { value: option.value, selected: option.value === value }, option.label)));
  const field = buildField({ label, hint, labelFor: selectId, control });
  return Object.defineProperty(field, 'value', { get: () => control.value, set: (next) => { control.value = next; }, enumerable: true });
}

export function checkboxField({ label, name, checked = false, disabled = false }) {
  const inputId = nextIdentifier('field');
  const control = h('input', { id: inputId, name, type: 'checkbox', checked, disabled });
  const element = h('div', { class: 'check-row' }, control, h('label', { for: inputId }, label));
  return {
    element, control, get checked() { return control.checked; }, set checked(next) { control.checked = next; }, setError() {}, focus() { control.focus(); },
  };
}

/** A region for errors that belong to the whole form rather than to one field. */
export function formBanner() {
  const element = h('div', { class: 'notice notice-error', role: 'alert', hidden: true });
  return {
    element,
    show(message) { element.textContent = message; element.hidden = false; },
    hide() { element.textContent = ''; element.hidden = true; },
  };
}

/**
 * Puts the server's field-level messages next to their fields and returns the leftover message (if any) for the banner.
 * @param {Record<string, {setError(message: string): void}>} fieldsByName
 */
export function showServerError(error, fieldsByName, banner) {
  if (!(error instanceof ApiError)) { banner.show(describeError(error)); return; }
  let placed = 0;
  for (const [name, message] of Object.entries(error.fieldErrors)) {
    if (fieldsByName[name]) { fieldsByName[name].setError(message); placed += 1; }
  }
  if (placed === 0 || Object.keys(error.fieldErrors).some((name) => !fieldsByName[name])) banner.show(error.message);
  else fieldsByName[Object.keys(error.fieldErrors)[0]]?.focus?.();
}

/** Applies client-side validation results ({field: message}) to the fields and focuses the first bad one. @returns {boolean} true when valid */
export function showClientErrors(errors, fieldsByName) {
  let firstInvalid = null;
  for (const [name, field] of Object.entries(fieldsByName)) {
    const message = errors[name] ?? '';
    field.setError(message);
    if (message && firstInvalid === null) firstInvalid = field;
  }
  firstInvalid?.focus?.();
  return firstInvalid === null;
}

// ---- dialogs and toasts -------------------------------------------------------------------------------------------------

export function openDialog({ title, content, onClose }) {
  const titleId = nextIdentifier('dialog-title');
  const dialog = h('dialog', { aria: { labelledby: titleId } },
    h('div', { class: 'dialog-body' }, h('h2', { id: titleId }, title), content));
  dialog.addEventListener('close', () => {
    dialog.remove();
    onClose?.(dialog.returnValue);
  });
  document.body.append(dialog);
  dialog.showModal();
  return { dialog, close: (returnValue) => dialog.close(returnValue) };
}

/** @returns {Promise<boolean>} true only when the person pressed the confirm button */
export function confirmDialog({ title, message, confirmLabel = 'Confirm', cancelLabel = 'Cancel', danger = false }) {
  return new Promise((resolve) => {
    let confirmed = false;
    const cancelButton = button({ label: cancelLabel, variant: 'secondary', onClick: () => handle.close('cancel') });
    const confirmButton = button({ label: confirmLabel, variant: danger ? 'danger' : 'primary', onClick: () => { confirmed = true; handle.close('confirm'); } });
    const handle = openDialog({
      title,
      content: [h('p', null, message), h('div', { class: 'form-actions' }, cancelButton, confirmButton)],
      onClose: () => resolve(confirmed),
    });
    cancelButton.focus();
  });
}

let toastRegion = null;

export function toast(message, kind = 'info') {
  if (toastRegion === null || !toastRegion.isConnected) {
    toastRegion = h('div', { class: 'toast-region', aria: { live: 'polite' } });
    document.body.append(toastRegion);
  }
  const element = h('div', { class: 'toast', dataset: { kind }, role: kind === 'error' ? 'alert' : 'status' }, message);
  toastRegion.append(element);
  setTimeout(() => element.remove(), kind === 'error' ? 8000 : 4500);
}

export const spinnerNotice = (message) => h('div', { class: 'notice', role: 'status' }, message);

/**
 * A dialog holding one form. validate() returns client-side errors ({field: message}); submit() performs the request and may throw an
 * ApiError, whose field messages are shown beside the matching fields. The dialog closes with "saved" when submit() succeeds.
 * @param {{title: string, fields: Record<string, {element: HTMLElement, setError(message: string): void, focus(): void}>, layout?: Node, submitLabel?: string, danger?: boolean, validate?: () => Record<string, string>, submit: () => Promise<void>, onClose?: (returnValue: string) => void}} options
 */
export function openFormDialog({ title, fields, layout, submitLabel = 'Save', danger = false, validate = () => ({}), submit, onClose }) {
  const banner = formBanner();
  const submitButton = h('button', { type: 'submit', class: ['btn', danger ? 'btn-danger' : 'btn-primary'] }, submitLabel);
  const cancelButton = button({ label: 'Cancel', onClick: () => handle.close('cancel') });
  const form = h('form', {
    class: 'stack',
    novalidate: true,
    on: {
      async submit(event) {
        event.preventDefault();
        banner.hide();
        if (!showClientErrors(validate(), fields)) return;
        await withBusy(submitButton, async () => {
          try {
            await submit();
            handle.close('saved');
          } catch (error) {
            if (!error.isUnauthorized) showServerError(error, fields, banner);
          }
        });
      },
    },
  }, banner.element, layout ?? h('div', { class: 'form-grid' }, Object.values(fields).map((field) => field.element)),
  h('div', { class: 'form-actions' }, cancelButton, submitButton));
  const handle = openDialog({ title, content: form, onClose });
  Object.values(fields)[0]?.focus();
  return handle;
}

/**
 * `<thead>` for a data table. Numeric columns are right-aligned like their cells; hidden ones (an actions column) keep only a screen-reader name.
 * @param {string[]} headings
 * @param {{numeric?: string[], hidden?: string[]}} [options]
 */
export function tableHead(headings, { numeric = [], hidden = [] } = {}) {
  return h('thead', null, h('tr', null, headings.map((heading) => h('th',
    { scope: 'col', class: numeric.includes(heading) ? 'num' : undefined },
    hidden.includes(heading) ? h('span', { class: 'visually-hidden' }, heading) : heading))));
}
