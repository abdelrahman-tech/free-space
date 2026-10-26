# Room Availability System — UML Class Diagram

Derived from: project idea, system requirements (FR-1…FR-9, NFR-1…NFR-6), use case descriptions (UC-1…UC-10), use case diagram, user stories, and the Top-3 use cases (UC-2, UC-3, UC-5).
**Change vs. the original requirements:** device verification uses a **registered public key** (device-bound key pair, challenge–response) instead of a MAC address.

## Figures

**Figure 1 — Domain class diagram** (14 classes + 4 enumerations)

![Domain class diagram](class-diagram-domain.png)

**Figure 2 — Service / control layer** (8 classes; collaborations between services)

![Service layer](class-diagram-services.png)

## 1. Relationships

| Type | Relation | Multiplicity | Justification |
|---|---|---|---|
| Inheritance | `User` ◁ `Instructor`, `Admin` | — | Both authenticate (UC-1) and hold permissions; they differ in data and behaviour (devices/sessions vs. administration). Any subtype is substitutable where a `User` is expected. |
| Inheritance | `Room` ◁ `LectureHall`, `Lab` | — | FR-2 distinguishes halls and labs; both share status, QR code, schedule. `Room` is abstract. |
| Composition | `Instructor` ◆— `Device` | 1 : 0..* | A key pair is meaningless without its owner; deleting a user must remove/revoke their devices (UC-7). Exclusive ownership. |
| Composition | `Room` ◆— `QRCode` | 1 : 1 | The QR code is generated with the room (UC-9 step 3) and has no meaning without it. |
| Composition | `UsageReport` ◆— `UsageReportEntry` | 1 : 0..* | Entries exist only inside the report that computed them (UC-10). `0..*` covers the "No data" flow (3a). |
| Aggregation | `User` ◇— `Permission` | 0..* : 0..* | Permissions are shared, many-to-many, and outlive any single user (UC-7). |
| Aggregation | `Room` ◇— `ScheduleSlot` | 1 : 0..* | A slot can be reassigned to another room and survives the room's removal from a timetable. |
| Association | `OccupancySession` → `Instructor` (conductedBy) | 0..* : 1 | Historical record; navigable from the session only. |
| Association | `OccupancySession` → `Room` (occupies) | 0..* : 1 | As above; basis for FR-9. |
| Association | `OccupancySession` → `Device` (scannedFrom) | 0..* : 1 | Records which enrolled device performed the check-in. |
| Association | `Device` — `ScanChallenge` (issuedFor) | 1 : 0..* | A challenge is bound to exactly one device. |
| Association | `UsageReportEntry` → `Room` (measures) | 0..* : 1 | Entry reports scheduled vs. actual minutes for one room. |

Services depend on the entities they operate on (`«use»` dependencies, omitted from the figures for legibility — see §3).

## 2. Device verification with registered public keys (replaces MAC, FR-6 / UC-6 / UC-8)

**Enrollment (UC-8)**
1. After login, the app generates a non-exportable key pair (Android Keystore / iOS Secure Enclave, or a WebAuthn credential) and calls `DeviceService.enrollDevice(user, publicKey, label, attestation)`.
2. The service verifies the platform attestation (Android Key Attestation / iOS App Attest) → `attestationVerified`, stores the `Device` with `status = PENDING`.
3. The Admin reviews the request and calls `approveDevice` → `APPROVED` (or `revokeDevice` → `REVOKED`).

**Scan (UC-3 including UC-6)**
1. App → `DeviceService.issueChallenge(user, deviceId)` → `ScanChallenge` (random nonce ≥ 128 bit, short TTL, single use).
2. User scans the QR code; the app signs `m = H(nonce ‖ qrToken ‖ deviceId)` with the private key → `σ`.
3. App → `OccupancyService.checkIn(user, qrToken, deviceId, challengeId, σ)`, which calls `DeviceService.verifyScan`.

`verifyScan` returns true iff all of the following hold:

```
device.status = APPROVED  ∧  device ∈ user.devices
∧ challenge.device = device  ∧  now ≤ challenge.expiresAt  ∧  ¬challenge.consumed
∧ Verify(device.publicKey, m, σ) = 1
```

`challenge.consumed ← true` is set atomically with the check, so a captured `(nonce, σ)` pair cannot be replayed. Binding `qrToken` and `deviceId` into `m` ties the signature to one room and one device.

## 3. Use case → class / operation traceability

| UC | Realised by |
|---|---|
| UC-1 Login | `AuthService.login`, `User.verifyPassword` |
| UC-2 View Available Rooms | `RoomService.listAvailableRooms`, `Room.isAvailable`, `RoomStatusPublisher.subscribe` (real-time, NFR-1) |
| UC-3 Scan QR (Check-in) | `OccupancyService.checkIn`, `QRCode.matches`, `Room.isAvailable` / `Room.occupy`, creates `OccupancySession` (alt 3a: room not available → rejected, no change) |
| UC-4 Check-out | `OccupancyService.checkOut`, `OccupancySession.close(MANUAL)`, `Room.release` |
| UC-5 Auto-Checkout | `AutoCheckoutScheduler.tick` → `findExpired` → `OccupancyService.autoCheckout`, `OccupancySession.isExpired` / `isActive` (alt 1a: already closed → no-op) |
| UC-6 Verify Device | `DeviceService.issueChallenge` / `verifyScan`, `ScanChallenge.isValid` / `consume`, `Device.isUsable` / `verifySignature` |
| UC-7 Manage Users & Permissions | `UserManagementService.createUser` / `updateUser` / `deleteUser` / `setPermissions`, `Permission` |
| UC-8 Register Devices | `DeviceService.enrollDevice` / `approveDevice` / `revokeDevice`, `Device.approve` / `revoke` |
| UC-9 Manage Rooms & QR Codes | `RoomService.createRoom` / `updateRoom` / `deleteRoom` / `regenerateQRCode`, `QRCode.generate` |
| UC-10 View Usage Reports | `ReportService.generateUsageReport`, `OccupancySession.actualMinutes`, `ScheduleSlot.durationMinutes`, `UsageReport`, `UsageReportEntry` |

## 4. Design decisions, assumptions and gaps

- **Gap — no use case creates the timetable.** UC-10 compares *scheduled* vs. *actual* time, so `ScheduleSlot` is required, but no use case adds or imports it. Add a use case (e.g. "Import Timetable") and a `ScheduleService`, or state that the timetable is loaded out of band.
- **Gap — requirement text still says MAC.** FR-6, UC-6, UC-8, AD-2 and the README should be reworded to "registered device (public-key verification)".
- **Check-in race (UC-3, step 3).** `Room.version` provides optimistic locking; the transition `AVAILABLE → OCCUPIED` must be an atomic compare-and-set in the same transaction that inserts the `OccupancySession`.
- **Auto-checkout reliability (NFR-5).** Expiry is driven by the persisted `OccupancySession.expectedEndTime`, scanned by `AutoCheckoutScheduler`, not by in-memory timers. `autoCheckout` is idempotent (UC-5 alt 1a).
- **`Room.status` is denormalised** from the active session so that FR-2 / NFR-1 reads are a single lookup. It is updated only inside `occupy()` / `release()`.
- **Doctor / TA is one class** (`Instructor`, with `InstructorTitle`), because the use cases give them identical behaviour. Split into subclasses only if their behaviour diverges.
- **Default duration** (1 / 1.5 h) is `Room.defaultDurationMinutes`, so labs and halls can differ. Move to a settings class if it should be global.
- **Users are deactivated, not hard-deleted** (`isActive`), so historical sessions keep valid references; a hard delete cascades to `Device` (composition).
- **`UsageReport` may be computed on demand** and not persisted; the class then acts as a value object.
- **Authentication token** (`AuthService.login` result) is stateless (e.g. signed token) and therefore not an entity.
- Attributes marked as suggestions beyond the documents: `LectureHall.isAmphitheater`, `Lab.labType`, `Room.version`, `Device.attestationVerified`, `ScanChallenge.*`.

## 5. Mermaid sources

The `.png` files are the reference renders (ELK layout). GitHub renders the blocks below natively; if its Mermaid build lacks the ELK layout it falls back to the default layout, which may route some edges less cleanly.

### Domain model

```mermaid
---
config:
  layout: elk
---
classDiagram
direction TB

%% ───────────── Users ─────────────
class User {
  <<abstract>>
  -userId : UUID
  -username : String
  -passwordHash : String
  -fullName : String
  -email : String
  -isActive : Boolean
  -createdAt : DateTime
  +verifyPassword(plain: String) Boolean
  +hasPermission(code: String) Boolean
  +deactivate() void
}
class Instructor {
  -employeeId : String
  -title : InstructorTitle
  -department : String
  +getActiveSession() OccupancySession
  +hasUsableDevice() Boolean
}
class Admin {
  -office : String
}
class Permission {
  -code : String
  -description : String
}

%% ───────────── Devices (public-key verification) ─────────────
class Device {
  -deviceId : UUID
  -label : String
  -publicKey : String
  -keyAlgorithm : String
  -keyFingerprint : String
  -attestationVerified : Boolean
  -status : DeviceStatus
  -enrolledAt : DateTime
  -approvedAt : DateTime
  +approve() void
  +revoke() void
  +isUsable() Boolean
  +verifySignature(data: Bytes, signature: Bytes) Boolean
}
class ScanChallenge {
  -challengeId : UUID
  -nonce : String
  -issuedAt : DateTime
  -expiresAt : DateTime
  -consumed : Boolean
  +isValid(now: DateTime) Boolean
  +consume() void
}

%% ───────────── Rooms ─────────────
class Room {
  <<abstract>>
  -roomId : UUID
  -code : String
  -building : String
  -floor : Integer
  -capacity : Integer
  -status : RoomStatus
  -defaultDurationMinutes : Integer
  -version : Long
  +isAvailable() Boolean
  +occupy() void
  +release() void
  +getCurrentSession() OccupancySession
}
class LectureHall {
  -isAmphitheater : Boolean
}
class Lab {
  -labType : String
}
class QRCode {
  -qrId : UUID
  -token : String
  -payload : String
  -generatedAt : DateTime
  -isActive : Boolean
  +generate() void
  +regenerate() void
  +matches(scannedToken: String) Boolean
  +toImage() Image
}
class ScheduleSlot {
  -slotId : UUID
  -dayOfWeek : DayOfWeek
  -startTime : Time
  -endTime : Time
  -courseCode : String
  -effectiveFrom : Date
  -effectiveTo : Date
  +durationMinutes() Integer
}

%% ───────────── Usage history ─────────────
class OccupancySession {
  -sessionId : UUID
  -checkInTime : DateTime
  -expectedEndTime : DateTime
  -checkOutTime : DateTime
  -checkOutType : CheckOutType
  +isActive() Boolean
  +isExpired(now: DateTime) Boolean
  +close(type: CheckOutType, at: DateTime) void
  +actualMinutes() Integer
}

%% ───────────── Reporting ─────────────
class UsageReport {
  -reportId : UUID
  -periodStart : Date
  -periodEnd : Date
  -generatedAt : DateTime
  +totalScheduledMinutes() Integer
  +totalActualMinutes() Integer
  +utilizationRate() Double
}
class UsageReportEntry {
  -date : Date
  -scheduledMinutes : Integer
  -actualMinutes : Integer
  +varianceMinutes() Integer
}

%% ───────────── Enumerations ─────────────
class RoomStatus {
  <<enumeration>>
  AVAILABLE
  OCCUPIED
}
class CheckOutType {
  <<enumeration>>
  MANUAL
  AUTO
}
class DeviceStatus {
  <<enumeration>>
  PENDING
  APPROVED
  REVOKED
}
class InstructorTitle {
  <<enumeration>>
  DOCTOR
  TEACHING_ASSISTANT
}

%% INHERITANCE
User <|-- Instructor
User <|-- Admin
Room <|-- LectureHall
Room <|-- Lab

%% COMPOSITION
Instructor "1" *-- "0..*" Device : owns
Room "1" *-- "1" QRCode : identifiedBy
UsageReport "1" *-- "0..*" UsageReportEntry : contains

%% AGGREGATION
Permission "0..*" --o "0..*" User : holds
Room "1" o-- "0..*" ScheduleSlot : timetable

%% ASSOCIATION
OccupancySession "0..*" --> "1" Instructor : conductedBy
OccupancySession "0..*" --> "1" Room : occupies
OccupancySession "0..*" --> "1" Device : scannedFrom
Device "1" -- "0..*" ScanChallenge : issuedFor
UsageReportEntry "0..*" --> "1" Room : measures
```

### Service layer

```mermaid
---
config:
  layout: elk
---
classDiagram
direction LR

class AuthService {
  <<service>>
  +login(username: String, password: String) String
  +logout(token: String) void
  +authenticate(token: String) User
  +authorize(user: User, code: String) Boolean
}
class RoomService {
  <<service>>
  +listRooms() List~Room~
  +listAvailableRooms() List~Room~
  +createRoom(data: RoomData) Room
  +updateRoom(roomId: UUID, data: RoomData) Room
  +deleteRoom(roomId: UUID) void
  +regenerateQRCode(roomId: UUID) QRCode
}
class OccupancyService {
  <<service>>
  +checkIn(user: Instructor, qrToken: String, deviceId: UUID, challengeId: UUID, signature: Bytes) OccupancySession
  +checkOut(user: Instructor) OccupancySession
  +autoCheckout(session: OccupancySession) void
}
class DeviceService {
  <<service>>
  +enrollDevice(user: Instructor, publicKey: String, label: String, attestation: Bytes) Device
  +approveDevice(deviceId: UUID) void
  +revokeDevice(deviceId: UUID) void
  +issueChallenge(user: Instructor, deviceId: UUID) ScanChallenge
  +verifyScan(user: Instructor, deviceId: UUID, challengeId: UUID, qrToken: String, signature: Bytes) Boolean
}
class AutoCheckoutScheduler {
  <<timer>>
  -intervalSeconds : Integer
  +tick() void
  +findExpired(now: DateTime) List~OccupancySession~
}
class RoomStatusPublisher {
  <<observer>>
  +subscribe(clientId: String) void
  +unsubscribe(clientId: String) void
  +broadcast(room: Room) void
}
class UserManagementService {
  <<service>>
  +createUser(data: UserData) User
  +updateUser(userId: UUID, data: UserData) User
  +deleteUser(userId: UUID) void
  +setPermissions(userId: UUID, codes: Set~String~) void
}
class ReportService {
  <<service>>
  +generateUsageReport(from: Date, to: Date) UsageReport
}

OccupancyService ..> DeviceService : include verifyScan (UC-3 to UC-6)
OccupancyService ..> RoomStatusPublisher : notify on status change
AutoCheckoutScheduler --> OccupancyService : autoCheckout() (UC-5)
RoomService ..> RoomStatusPublisher : notify on room change
```
