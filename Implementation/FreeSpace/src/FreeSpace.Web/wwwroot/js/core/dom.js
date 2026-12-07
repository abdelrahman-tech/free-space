// Safe element construction. Nothing here ever parses HTML, so text from the server (names, labels, course codes)
// can never become markup. The page's Content-Security-Policy forbids inline scripts and styles, and this module
// refuses the props that would need them (on* attributes, style, innerHTML) instead of silently allowing them.

let documentRef = globalThis.document;

/** Replaces the document used to create nodes. Tests pass a linkedom document; pages never call this. */
export function setDocument(documentToUse) {
  documentRef = documentToUse;
}

const TAG_NAME = /^[a-z][a-z0-9]*$/;
const ATTRIBUTE_NAME = /^[a-zA-Z_:][-a-zA-Z0-9_:.]*$/;
const CSS_VARIABLE_NAME = /^--[a-zA-Z0-9_-]+$/;
const DATA_KEY = /^[a-z][a-zA-Z0-9]*$/;
const ARIA_KEY = /^[a-z]+$/;
const EVENT_NAME = /^[a-z][a-z0-9:-]*$/;
const SAFE_SCHEMES = new Set(['http', 'https', 'mailto', 'tel']);
const URL_ATTRIBUTES = new Set(['href', 'src', 'action', 'formaction', 'poster']);
const FORBIDDEN_TAGS = new Set(['script', 'style', 'iframe', 'frame', 'frameset', 'object', 'embed', 'link', 'meta', 'base', 'noscript', 'template']);
const FORBIDDEN_PROPS = new Set(['style', 'innerhtml', 'outerhtml', 'srcdoc']);

const isNodeLike = (value) => value !== null && typeof value === 'object' && typeof value.nodeType === 'number';

function isPlainObject(value) {
  if (value === null || typeof value !== 'object') return false;
  const prototype = Object.getPrototypeOf(value);
  return prototype === Object.prototype || prototype === null;
}

/** True for same-site paths, fragments, queries and the web/mail/phone schemes; false for javascript:, data:, vbscript:, //host and the like. */
export function isSafeUrl(value) {
  if (typeof value !== 'string') return false;
  // Browsers drop tabs, newlines and other control characters inside a URL, so "java\tscript:" must be judged as "javascript:".
  const squeezed = value.replace(/[\p{Cc}\s]/gu, '');
  if (squeezed === '') return false;
  // Browsers read a backslash as a slash in http(s) URLs, so "/\host" and "\\host" are as off-site as "//host".
  if (/^[\\/]{2}/.test(squeezed) || squeezed.startsWith('\\')) return false;
  const scheme = /^([a-zA-Z][a-zA-Z0-9+.-]*):/.exec(squeezed);
  if (scheme) return SAFE_SCHEMES.has(scheme[1].toLowerCase());
  return true;
}

function classNames(value) {
  if (typeof value === 'string') return value.trim();
  if (Array.isArray(value)) return value.flat(Infinity).filter((part) => typeof part === 'string' && part.trim() !== '').map((part) => part.trim()).join(' ');
  throw new TypeError('"class" must be a string or an array of strings.');
}

const kebab = (key) => key.replace(/[A-Z]/g, (letter) => `-${letter.toLowerCase()}`);

function attributeText(name, value) {
  if (value === true) return '';
  if (typeof value === 'string' || typeof value === 'number' || typeof value === 'bigint') return String(value);
  throw new TypeError(`Attribute "${name}" must be a string, number or boolean.`);
}

function applyProps(element, props) {
  for (const [name, value] of Object.entries(props)) {
    const lowered = name.toLowerCase();
    // "on" itself is this module's own event-listener prop; every other on* name is an inline handler attribute.
    if ((lowered.startsWith('on') && lowered !== 'on') || FORBIDDEN_PROPS.has(lowered)) {
      throw new TypeError(`The "${name}" prop is not allowed. Use the "on" prop for events and the "vars" prop for CSS custom properties.`);
    }
    if (value === undefined || value === null) continue;

    switch (name) {
      case 'class':
      case 'className': {
        const joined = classNames(value);
        if (joined) element.setAttribute('class', joined);
        break;
      }
      case 'dataset':
        for (const [key, data] of Object.entries(value)) {
          if (!DATA_KEY.test(key)) throw new TypeError(`Invalid data key "${key}".`);
          if (data !== undefined && data !== null && data !== false) element.setAttribute(`data-${kebab(key)}`, attributeText(key, data));
        }
        break;
      case 'aria':
        for (const [key, state] of Object.entries(value)) {
          if (!ARIA_KEY.test(key)) throw new TypeError(`Invalid aria key "${key}".`);
          if (state !== undefined && state !== null) element.setAttribute(`aria-${key}`, typeof state === 'boolean' ? String(state) : attributeText(key, state));
        }
        break;
      case 'vars':
        for (const [variable, setting] of Object.entries(value)) {
          if (!CSS_VARIABLE_NAME.test(variable)) throw new TypeError(`Invalid CSS variable name "${variable}".`);
          if (setting !== undefined && setting !== null) element.style.setProperty(variable, String(setting));
        }
        break;
      case 'on':
        for (const [eventName, handler] of Object.entries(value)) {
          if (!EVENT_NAME.test(eventName)) throw new TypeError(`Invalid event name "${eventName}".`);
          if (typeof handler !== 'function') throw new TypeError(`The "${eventName}" handler must be a function.`);
          element.addEventListener(eventName, handler);
        }
        break;
      default: {
        if (value === false) break;
        if (!ATTRIBUTE_NAME.test(name)) throw new TypeError(`Invalid attribute name "${name}".`);
        const text = attributeText(name, value);
        if (URL_ATTRIBUTES.has(lowered) && !isSafeUrl(text)) throw new TypeError(`The URL given for "${name}" is not allowed.`);
        element.setAttribute(name, text);
      }
    }
  }
  if (element.getAttribute('target') === '_blank' && !element.hasAttribute('rel')) element.setAttribute('rel', 'noopener noreferrer');
}

function appendChildren(parent, children) {
  for (const child of children) {
    if (child === null || child === undefined || typeof child === 'boolean') continue;
    if (Array.isArray(child)) appendChildren(parent, child);
    else if (isNodeLike(child)) parent.appendChild(child);
    else if (typeof child === 'string' || typeof child === 'number' || typeof child === 'bigint') parent.appendChild(documentRef.createTextNode(String(child)));
    else throw new TypeError('A child must be text, a number, a DOM node, or an array of those.');
  }
}

/**
 * Hyperscript: h('button', { class: 'btn', on: { click } }, 'Save').
 * The props argument may be left out: h('p', 'text').
 */
export function h(tag, props, ...children) {
  if (typeof tag !== 'string' || !TAG_NAME.test(tag)) throw new TypeError('The tag must be a lower-case element name such as "div".');
  if (FORBIDDEN_TAGS.has(tag)) throw new TypeError(`<${tag}> elements cannot be created from script.`);
  const element = documentRef.createElement(tag);
  if (isPlainObject(props)) applyProps(element, props);
  else children.unshift(props);
  appendChildren(element, children);
  return element;
}

export function text(value) {
  return documentRef.createTextNode(String(value ?? ''));
}

export function fragment(...children) {
  const container = documentRef.createDocumentFragment();
  appendChildren(container, children);
  return container;
}

export function clear(node) {
  while (node.firstChild) node.removeChild(node.firstChild);
  return node;
}

/** Replaces everything inside parent with the given children. */
export function mount(parent, ...children) {
  clear(parent);
  appendChildren(parent, children);
  return parent;
}
