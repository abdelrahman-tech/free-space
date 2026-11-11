import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import { parseHTML } from 'linkedom';
import { clear, fragment, h, isSafeUrl, mount, setDocument, text } from '../../../src/FreeSpace.Web/wwwroot/js/core/dom.js';

const { document } = parseHTML('<!doctype html><html><head></head><body></body></html>');
setDocument(document);

describe('h: elements and children', () => {
  it('creates an element with text children', () => {
    const element = h('p', null, 'Hello ', 'world');
    assert.equal(element.tagName, 'P');
    assert.equal(element.textContent, 'Hello world');
  });
  it('lets the props argument be omitted', () => {
    assert.equal(h('p', 'plain').textContent, 'plain');
    assert.equal(h('ul', [h('li', 'a'), h('li', 'b')]).children.length, 2);
    assert.equal(h('div', h('span', 'x')).firstChild.tagName, 'SPAN');
  });
  it('never parses markup: angle brackets stay text', () => {
    const payload = '<img src=x onerror=alert(1)><script>alert(2)</script>';
    const element = h('p', null, payload);
    assert.equal(element.children.length, 0);
    assert.equal(element.textContent, payload);
    assert.ok(!element.innerHTML.includes('<img'));
  });
  it('skips null, undefined and booleans so "cond && node" works', () => {
    const element = h('div', null, null, undefined, false, true, 'kept');
    assert.equal(element.childNodes.length, 1);
    assert.equal(element.textContent, 'kept');
  });
  it('renders numbers including zero', () => assert.equal(h('span', null, 0, ' / ', 12).textContent, '0 / 12'));
  it('flattens nested arrays in order', () => assert.equal(h('div', null, ['a', ['b', ['c']]], 'd').textContent, 'abcd'));
  it('rejects objects as children instead of printing [object Object]', () => {
    assert.throws(() => h('div', null, { not: 'a node' }), TypeError);
    assert.throws(() => h('div', null, () => 1), TypeError);
  });
  it('rejects tag names that are not plain lower-case elements', () => {
    for (const bad of ['', 'Div', 'div class="x"', 'a b', '1p', '<div>', null, undefined, 5]) assert.throws(() => h(bad), TypeError, String(bad));
  });
  it('refuses elements that load or run code', () => {
    for (const tag of ['script', 'style', 'iframe', 'object', 'embed', 'link', 'meta', 'base']) assert.throws(() => h(tag), TypeError, tag);
  });
});

describe('h: attributes', () => {
  it('sets string and number attributes', () => {
    const element = h('input', { type: 'number', min: 0, max: '10', name: 'capacity' });
    assert.equal(element.getAttribute('min'), '0');
    assert.equal(element.getAttribute('max'), '10');
    assert.equal(element.getAttribute('name'), 'capacity');
  });
  it('writes true as a present boolean attribute and omits false, null and undefined', () => {
    const element = h('button', { disabled: true, hidden: false, title: null, id: undefined });
    assert.equal(element.hasAttribute('disabled'), true);
    assert.equal(element.getAttribute('disabled'), '');
    assert.equal(element.hasAttribute('hidden'), false);
    assert.equal(element.hasAttribute('title'), false);
    assert.equal(element.hasAttribute('id'), false);
  });
  it('keeps zero and the empty string as real values', () => {
    const element = h('input', { value: 0, placeholder: '' });
    assert.equal(element.getAttribute('value'), '0');
    assert.equal(element.getAttribute('placeholder'), '');
  });
  it('escapes attribute values by construction', () => {
    const element = h('a', { href: '/x', title: '" onmouseover="alert(1)' });
    assert.equal(element.getAttribute('title'), '" onmouseover="alert(1)');
    assert.equal(element.hasAttribute('onmouseover'), false);
  });
  it('rejects values that are not strings, numbers or booleans', () => {
    assert.throws(() => h('div', { title: { a: 1 } }), TypeError);
    assert.throws(() => h('div', { title: [1] }), TypeError);
  });
  it('rejects malformed attribute names', () => {
    for (const bad of ['a b', '"x', 'x=y', '>', '']) assert.throws(() => h('div', { [bad]: 'v' }), TypeError, bad);
  });
  it('adds rel="noopener noreferrer" to target=_blank links unless rel is given', () => {
    assert.equal(h('a', { href: '/x', target: '_blank' }).getAttribute('rel'), 'noopener noreferrer');
    assert.equal(h('a', { href: '/x', target: '_blank', rel: 'help' }).getAttribute('rel'), 'help');
    assert.equal(h('a', { href: '/x' }).hasAttribute('rel'), false);
  });
});

describe('h: class, dataset and aria', () => {
  it('accepts a class string and trims it', () => assert.equal(h('div', { class: '  card wide ' }).getAttribute('class'), 'card wide'));
  it('joins a class array and drops falsy entries', () => {
    assert.equal(h('div', { class: ['a', false, null, '', 'b', [undefined, 'c']] }).getAttribute('class'), 'a b c');
  });
  it('accepts className as an alias and skips an empty class list', () => {
    assert.equal(h('div', { className: 'x' }).getAttribute('class'), 'x');
    assert.equal(h('div', { class: [] }).hasAttribute('class'), false);
  });
  it('rejects a non-string class', () => assert.throws(() => h('div', { class: 5 }), TypeError));
  it('converts dataset keys to data-* attributes', () => {
    const element = h('li', { dataset: { roomId: 'abc', status: 'occupied', skip: null } });
    assert.equal(element.getAttribute('data-room-id'), 'abc');
    assert.equal(element.getAttribute('data-status'), 'occupied');
    assert.equal(element.hasAttribute('data-skip'), false);
  });
  it('rejects dataset keys that could break out of the attribute name', () => {
    for (const bad of ['Room', 'a b', 'a-b', '"x']) assert.throws(() => h('li', { dataset: { [bad]: '1' } }), TypeError, bad);
  });
  it('writes aria booleans explicitly, including false', () => {
    const element = h('button', { aria: { expanded: false, pressed: true, label: 'Close', busy: null } });
    assert.equal(element.getAttribute('aria-expanded'), 'false');
    assert.equal(element.getAttribute('aria-pressed'), 'true');
    assert.equal(element.getAttribute('aria-label'), 'Close');
    assert.equal(element.hasAttribute('aria-busy'), false);
  });
  it('rejects invalid aria keys', () => assert.throws(() => h('div', { aria: { 'x y': 'z' } }), TypeError));
});

describe('h: events', () => {
  it('attaches listeners with addEventListener and does not create on* attributes', () => {
    let clicks = 0;
    const button = h('button', { on: { click: () => { clicks += 1; } } }, 'Go');
    button.dispatchEvent(new document.defaultView.Event('click'));
    button.dispatchEvent(new document.defaultView.Event('click'));
    assert.equal(clicks, 2);
    assert.equal(button.hasAttribute('onclick'), false);
  });
  it('supports several events on one element', () => {
    const seen = [];
    const input = h('input', { on: { input: () => seen.push('input'), change: () => seen.push('change') } });
    input.dispatchEvent(new document.defaultView.Event('input'));
    input.dispatchEvent(new document.defaultView.Event('change'));
    assert.deepEqual(seen, ['input', 'change']);
  });
  it('rejects handlers that are strings (which would be code) or missing', () => {
    assert.throws(() => h('button', { on: { click: 'alert(1)' } }), TypeError);
    assert.throws(() => h('button', { on: { click: undefined } }), TypeError);
  });
  it('rejects odd event names', () => assert.throws(() => h('button', { on: { 'click"x': () => {} } }), TypeError));
  it('rejects on* props in any case, even with a function value or null', () => {
    for (const bad of ['onclick', 'onClick', 'ONLOAD', 'onerror', 'onmouseover']) {
      assert.throws(() => h('div', { [bad]: () => {} }), TypeError, bad);
    }
    assert.throws(() => h('div', { onclick: null }), TypeError);
  });
});

describe('h: forbidden props and CSS variables', () => {
  it('rejects inline style, innerHTML, outerHTML and srcdoc', () => {
    for (const bad of ['style', 'innerHTML', 'outerHTML', 'srcdoc', 'STYLE', 'InnerHtml']) assert.throws(() => h('div', { [bad]: 'x' }), TypeError, bad);
  });
  it('sets custom properties through the CSS object model, not a style attribute', () => {
    const element = h('div', { vars: { '--used': 0.5, '--tone': 'red' } });
    assert.equal(element.style.getPropertyValue('--used'), '0.5');
    assert.equal(element.style.getPropertyValue('--tone'), 'red');
  });
  it('rejects variable names that are not custom properties', () => {
    for (const bad of ['color', '--', '--a b', '--a;b', 'a']) assert.throws(() => h('div', { vars: { [bad]: '1' } }), TypeError, bad);
  });
  it('skips null variables', () => assert.equal(h('div', { vars: { '--x': null } }).style.getPropertyValue('--x'), ''));
  it('keeps zero as a real variable value', () => assert.equal(h('div', { vars: { '--used': 0 } }).style.getPropertyValue('--used'), '0'));
  it('rejects style even when it is null or empty, so the rule does not depend on the value', () => {
    assert.throws(() => h('div', { style: null }), TypeError);
    assert.throws(() => h('div', { style: '' }), TypeError);
  });
});

describe('isSafeUrl and URL attributes', () => {
  it('accepts site paths, queries, fragments and web schemes', () => {
    for (const ok of ['/board.html', '/scan.html?t=abc', '#top', '?q=1', 'https://example.com/x', 'http://example.com', 'mailto:a@b.cd', 'tel:+20100', 'relative/path']) {
      assert.equal(isSafeUrl(ok), true, ok);
    }
  });
  it('rejects javascript:, data:, vbscript: and file: in any case', () => {
    for (const bad of ['javascript:alert(1)', 'JaVaScRiPt:alert(1)', 'data:text/html;base64,AAAA', 'vbscript:x', 'file:///etc/passwd', 'blob:https://x/y']) {
      assert.equal(isSafeUrl(bad), false, bad);
    }
  });
  it('rejects schemes hidden by whitespace and control characters that browsers ignore', () => {
    for (const bad of [' javascript:alert(1)', 'java\tscript:alert(1)', 'java\nscript:alert(1)', '\u0001javascript:x', 'jav&#x61;script:x'.replace('&#x61;', '\u0000a')]) {
      assert.equal(isSafeUrl(bad), false, JSON.stringify(bad));
    }
  });
  it('rejects protocol-relative and backslash URLs that leave the site', () => {
    for (const bad of ['//evil.example', '/\\evil.example', '\\\\evil.example', '\\evil']) assert.equal(isSafeUrl(bad), false, bad);
  });
  it('rejects empty and non-string values', () => {
    for (const bad of ['', '   ', null, undefined, 5, {}]) assert.equal(isSafeUrl(bad), false, String(bad));
  });
  it('h refuses an unsafe href, src or action', () => {
    assert.throws(() => h('a', { href: 'javascript:alert(1)' }), TypeError);
    assert.throws(() => h('img', { src: 'data:image/svg+xml,<svg onload=alert(1)>' }), TypeError);
    assert.throws(() => h('form', { action: '//evil.example/steal' }), TypeError);
  });
  it('h still allows a safe image source', () => assert.equal(h('img', { src: '/api/rooms/x/qr.svg', alt: 'QR' }).getAttribute('src'), '/api/rooms/x/qr.svg'));
});

describe('text, fragment, clear and mount', () => {
  it('text makes a text node and tolerates null', () => {
    assert.equal(text('a<b').textContent, 'a<b');
    assert.equal(text(null).textContent, '');
    assert.equal(text(7).textContent, '7');
  });
  it('fragment collects children and then moves them into the parent in order', () => {
    const parent = h('div');
    parent.appendChild(fragment(h('i', 'a'), 'b', [h('i', 'c')]));
    assert.equal(parent.textContent, 'abc');
    assert.equal(parent.childNodes.length, 3);
  });
  it('clear removes every child and returns the node', () => {
    const node = h('div', null, 'a', h('b', 'c'), 'd');
    assert.equal(clear(node), node);
    assert.equal(node.childNodes.length, 0);
  });
  it('clear is harmless on an empty node', () => assert.equal(clear(h('div')).childNodes.length, 0));
  it('mount replaces the previous content rather than appending to it', () => {
    const root = h('main', null, 'old');
    mount(root, h('p', 'new'));
    mount(root, h('p', 'newer'), null, 'x');
    assert.equal(root.textContent, 'newerx');
    assert.equal(root.childNodes.length, 2);
  });
  it('mount rejects a bad child but only after clearing, so callers should build children first', () => {
    const root = h('main', null, 'old');
    assert.throws(() => mount(root, { bad: true }), TypeError);
  });
});
