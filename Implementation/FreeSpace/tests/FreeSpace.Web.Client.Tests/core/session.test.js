import assert from 'node:assert/strict';
import { describe, it } from 'node:test';
import {
  hasPermission, homePathFor, NAV_ITEMS, navItemsFor, Permission, safeNextPath,
} from '../../../src/FreeSpace.Web/wwwroot/js/core/session.js';

const user = (...permissions) => ({ permissions });

describe('hasPermission', () => {
  it('is true for a granted code', () => assert.equal(hasPermission(user(Permission.viewRooms), 'VIEW_ROOMS'), true));
  it('is false for a missing code', () => assert.equal(hasPermission(user(Permission.viewRooms), 'MANAGE_USERS'), false));
  it('is case-sensitive, like the server', () => assert.equal(hasPermission(user('VIEW_ROOMS'), 'view_rooms'), false));
  it('is false for null, undefined and users without a permission list', () => {
    for (const bad of [null, undefined, {}, { permissions: null }, { permissions: 'VIEW_ROOMS' }]) assert.equal(hasPermission(bad, 'VIEW_ROOMS'), false);
  });
  it('is false for an empty permission list', () => assert.equal(hasPermission(user(), 'VIEW_ROOMS'), false));
});

describe('navItemsFor', () => {
  const labels = (user) => navItemsFor(user).map((item) => item.label);
  it('always offers the account page', () => assert.deepEqual(labels(user()), ['Account']));
  it('gives an instructor the board, phones and account', () => {
    assert.deepEqual(labels(user(Permission.viewRooms, Permission.checkIn)), ['Rooms', 'My phones', 'Account']);
  });
  it('gives a full administrator every entry', () => assert.equal(navItemsFor(user(...Object.values(Permission))).length, NAV_ITEMS.length));
  it('hides admin entries the user lacks permission for', () => {
    assert.ok(!labels(user(Permission.viewRooms)).includes('Users'));
    assert.ok(labels(user(Permission.viewRooms, Permission.manageUsers)).includes('Users'));
  });
  it('lists the board before the admin pages', () => assert.equal(labels(user(...Object.values(Permission)))[0], 'Rooms'));
  it('shows nothing but the account page for a null user', () => assert.deepEqual(labels(null), ['Account']));
});

describe('safeNextPath', () => {
  it('keeps a same-site path with its query', () => assert.equal(safeNextPath('/scan.html?t=abc'), '/scan.html?t=abc'));
  it('rejects absolute URLs', () => assert.equal(safeNextPath('https://evil.example/'), '/board.html'));
  it('rejects protocol-relative URLs', () => assert.equal(safeNextPath('//evil.example'), '/board.html'));
  it('rejects backslash tricks that browsers treat as slashes', () => {
    assert.equal(safeNextPath('/\\evil.example'), '/board.html');
    assert.equal(safeNextPath('\\\\evil.example'), '/board.html');
  });
  it('rejects javascript: and relative-without-slash values', () => {
    assert.equal(safeNextPath('javascript:alert(1)'), '/board.html');
    assert.equal(safeNextPath('board.html'), '/board.html');
  });
  it('rejects control characters such as CR/LF', () => assert.equal(safeNextPath('/ok\r\nSet-Cookie: x=1'), '/board.html'));
  it('uses the supplied fallback for missing or empty values', () => {
    assert.equal(safeNextPath(null, '/account.html'), '/account.html');
    assert.equal(safeNextPath('', '/account.html'), '/account.html');
  });
  it('rejects absurdly long values', () => assert.equal(safeNextPath(`/${'a'.repeat(3000)}`), '/board.html'));
});

describe('homePathFor', () => {
  it('sends users who can view rooms to the board', () => assert.equal(homePathFor(user(Permission.viewRooms)), '/board.html'));
  it('sends users without that permission to their account page', () => assert.equal(homePathFor(user(Permission.checkIn)), '/account.html'));
  it('copes with a missing user', () => assert.equal(homePathFor(null), '/account.html'));
  it('does not depend on admin rights', () => assert.equal(homePathFor(user(Permission.manageUsers)), '/account.html'));
  it('uses an absolute path', () => assert.ok(homePathFor(user(Permission.viewRooms)).startsWith('/')));
});
