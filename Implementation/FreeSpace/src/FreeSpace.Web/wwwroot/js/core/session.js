// Session-related pure helpers: permissions, navigation and safe post-login redirects.

export const Permission = Object.freeze({
  viewRooms: 'VIEW_ROOMS',
  checkIn: 'CHECK_IN',
  manageUsers: 'MANAGE_USERS',
  manageDevices: 'MANAGE_DEVICES',
  manageRooms: 'MANAGE_ROOMS',
  viewReports: 'VIEW_REPORTS',
});

export const NAV_ITEMS = Object.freeze([
  { href: '/board.html', label: 'Rooms', permission: Permission.viewRooms },
  { href: '/devices.html', label: 'My phones', permission: Permission.checkIn },
  { href: '/admin/rooms.html', label: 'Manage rooms', permission: Permission.manageRooms },
  { href: '/admin/schedule.html', label: 'Timetable', permission: Permission.manageRooms },
  { href: '/admin/devices.html', label: 'Phones', permission: Permission.manageDevices },
  { href: '/admin/users.html', label: 'Users', permission: Permission.manageUsers },
  { href: '/admin/reports.html', label: 'Reports', permission: Permission.viewReports },
  { href: '/account.html', label: 'Account', permission: null },
]);

/** @param {{permissions?: string[]} | null | undefined} user */
export function hasPermission(user, code) {
  return Boolean(user && Array.isArray(user.permissions) && user.permissions.includes(code));
}

/** The navigation entries this user may see, in display order. */
export const navItemsFor = (user) => NAV_ITEMS.filter((item) => item.permission === null || hasPermission(user, item.permission));

/**
 * Accepts only same-site paths ("/board.html?x=1"), so a crafted "?next=https://evil.example" cannot turn the sign-in page into an
 * open redirect. Protocol-relative ("//host"), backslash tricks and control characters fall back to the default.
 */
export function safeNextPath(next, fallback = '/board.html') {
  if (typeof next !== 'string' || next.length === 0 || next.length > 2048) return fallback;
  if (!next.startsWith('/') || next.startsWith('//') || next.includes('\\') || /[\u0000-\u001f\u007f]/.test(next)) return fallback;
  return next;
}

/** Where to send a signed-in user who opens the root page. */
export const homePathFor = (user) => (hasPermission(user, Permission.viewRooms) ? '/board.html' : '/account.html');
