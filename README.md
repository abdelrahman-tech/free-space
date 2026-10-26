# Free Space: Room Availability System

A web application that shows the **real-time status of lecture halls and labs** (Available / Occupied) at the college. Rooms are claimed by physically scanning a QR code on the door, so status reflects actual presence rather than only the static timetable.

## Problem

Time and effort are wasted searching for empty halls and labs when a section or makeup lecture is needed. When a lecture is cancelled or postponed, the room often stays locked and unused because nobody knows it is free. This system makes room status visible live and logs real usage.

## How It Works

1. Every hall/lab has a **QR code** on its door.
2. A Doctor or TA scans the code on entry; the room is immediately set to **Occupied** for a default duration (e.g., 1 or 1.5 hours).
3. If the session ends early, the user **checks out** and the room becomes **Available** at once.
4. If the user forgets, the system performs an **auto-checkout** when the default duration expires.
5. Scans are accepted only from **registered devices** (MAC address verification) by logged-in users.

## Users

| Role | Capabilities |
|------|--------------|
| **Doctor / TA** | Log in, view available rooms, scan QR (check-in), check out |
| **Admin** (Student Affairs / college administration) | Manage users and permissions, register approved devices, manage rooms and QR codes, view usage reports |
| **System Timer** | Triggers auto-checkout when the default duration ends |

## Features

- Username/password login
- Real-time room status board (Available / Occupied)
- QR-based check-in and manual check-out
- Automatic checkout on timeout
- Device (MAC address) verification for scans
- Admin management of users, permissions, rooms, QR codes, and devices
- Historical usage logging and reports comparing **scheduled time vs. actual usage**

## Requirements

### Functional

| ID | Requirement |
|----|-------------|
| FR-1 | Users log in with username and password |
| FR-2 | Display room status (Available / Occupied) in real time |
| FR-3 | Scan a room's QR code to set it to Occupied for a default duration |
| FR-4 | Manual check-out frees the room immediately |
| FR-5 | Auto-checkout when the default duration ends |
| FR-6 | Accept scans only from registered devices (MAC verification) |
| FR-7 | Admin manages user accounts and permissions |
| FR-8 | Admin manages rooms and approved devices |
| FR-9 | Record historical usage and generate scheduled-vs-actual reports |

### Non-Functional

| ID | Category | Requirement |
|----|----------|-------------|
| NFR-1 | Performance | Status updates visible to all users within 2 seconds |
| NFR-2 | Security | Encrypted passwords, HTTPS, no status change without login |
| NFR-3 | Usability | Simple interface, usable from a mobile phone |
| NFR-4 | Compatibility | Common browsers and different screen sizes |
| NFR-5 | Reliability | Runs continuously; auto-checkout guaranteed even if the user forgets |
| NFR-6 | Scalability | Supports more rooms and users without performance loss |

## Use Cases

| ID | Use Case | Actor |
|----|----------|-------|
| UC-1 | Login | Doctor/TA, Admin |
| UC-2 | View Available Rooms | Doctor/TA |
| UC-3 | Scan QR Code (Check-in) | Doctor/TA |
| UC-4 | Check-out | Doctor/TA |
| UC-5 | Auto-Checkout | System Timer |
| UC-6 | Verify Device (MAC Address) — included in UC-3 | System |
| UC-7 | Manage Users & Permissions | Admin |
| UC-8 | Register Devices (MAC Address) | Admin |
| UC-9 | Manage Rooms & QR Codes | Admin |
| UC-10 | View Usage Reports | Admin |

## User Stories

**Doctors & TAs**
- US-1: Log in with a personal account to use the system securely.
- US-2: See which halls and labs are available right now.
- US-3: Scan the door QR code so the room becomes Occupied immediately.
- US-4: Check out when the session ends early.
- US-5: Have the room freed automatically if I forget to check out.

**Admin**
- AD-1: Add user accounts and set permissions.
- AD-2: Register MAC addresses of Doctors'/TAs' phones.
- AD-3: View actual-vs-scheduled usage reports.

## Design Notes

- **MAC address verification:** mobile browsers and modern mobile operating systems generally do not expose the device MAC address to web pages (and often randomize it). Implementing FR-6 may require an alternative device identifier (e.g., a registered device token or an installed app/PWA). Revisit this during implementation.
- **Auto-checkout reliability (NFR-5):** drive expiry from a persisted `occupied_until` timestamp, checked server-side, rather than relying only on in-memory timers.
- **Real-time updates (NFR-1):** WebSockets or Server-Sent Events are suitable for pushing status changes to clients within 2 seconds.

## Documentation

The repository contains the project's analysis and design documents:

- Project idea (Arabic)
- System requirements (functional and non-functional)
- Use case descriptions
- Use case diagram
- User stories

## Team

1. عبدالرحمن عبده شاهين
2. عبدالرحمن هاني
3. عبدالحميد محمد عبد الحميد
4. شريف عاشور
5. زياد محمد أماره
6. عمر محمد صبحي عبدالهادي

## Status

Analysis and design phase. Implementation has not started.
