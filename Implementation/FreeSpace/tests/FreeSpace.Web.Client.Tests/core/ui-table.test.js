import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import { parseHTML } from 'linkedom';
import { setDocument } from '../../../src/FreeSpace.Web/wwwroot/js/core/dom.js';
import { tableHead } from '../../../src/FreeSpace.Web/wwwroot/js/ui.js';

const { document } = parseHTML('<!doctype html><html><head></head><body></body></html>');
setDocument(document);

const headersOf = (head) => [...head.querySelectorAll('th')];

describe('tableHead', () => {
  it('builds one header row with a column header per heading, in order', () => {
    const head = tableHead(['Room', 'Seats', 'Type']);
    assert.equal(head.tagName, 'THEAD');
    assert.equal(head.querySelectorAll('tr').length, 1);
    assert.deepEqual(headersOf(head).map((header) => header.textContent), ['Room', 'Seats', 'Type']);
  });
  it('marks every header as a column header for screen readers', () => {
    assert.ok(headersOf(tableHead(['A', 'B'])).every((header) => header.getAttribute('scope') === 'col'));
  });
  it('right-aligns only the numeric columns', () => {
    const headers = headersOf(tableHead(['Room', 'Used', 'Difference'], { numeric: ['Used', 'Difference'] }));
    assert.deepEqual(headers.map((header) => header.classList.contains('num')), [false, true, true]);
  });
  it('keeps a hidden heading readable by screen readers but not visible', () => {
    const [, actions] = headersOf(tableHead(['Room', 'Actions'], { hidden: ['Actions'] }));
    assert.equal(actions.textContent, 'Actions');
    assert.equal(actions.querySelector('.visually-hidden')?.textContent, 'Actions');
  });
  it('can hide a heading and right-align it at the same time', () => {
    const [header] = headersOf(tableHead(['Total'], { numeric: ['Total'], hidden: ['Total'] }));
    assert.ok(header.classList.contains('num') && header.querySelector('.visually-hidden'));
  });
  it('produces an empty row for no headings', () => {
    const head = tableHead([]);
    assert.equal(head.querySelectorAll('th').length, 0);
    assert.equal(head.querySelectorAll('tr').length, 1);
  });
  it('treats heading text as text, never as markup', () => {
    const [header] = headersOf(tableHead(['<img src=x onerror=alert(1)>']));
    assert.equal(header.children.length, 0);
    assert.equal(header.textContent, '<img src=x onerror=alert(1)>');
  });
});
