#!/usr/bin/env python3
"""Cross-checks the UML class diagrams (PlantUML sources) against the C# code.

For every class/enum/interface in the diagram: the type must exist under src/. For every attribute and operation: an identifier with the
same name (PascalCase, optional Async suffix, or a get/is prefix turned into a property) must appear somewhere in the type's declaring
file(s). Prints the misses so they can be judged by hand (a renamed or relocated member is a miss until it is explained).
"""
import re, sys, pathlib

root = pathlib.Path(__file__).resolve().parent.parent
diagram_files = [pathlib.Path(a) for a in sys.argv[1:]]
sources = {p: p.read_text(encoding="utf-8") for p in (root / "src").rglob("*.cs") if "/obj/" not in str(p) and "/bin/" not in str(p)}

def pascal(name):
    return name[:1].upper() + name[1:]

decl = re.compile(r"\b(?:class|record|struct|enum|interface)\s+([A-Za-z_]\w*)")
declared = {}
for path, text in sources.items():
    for match in decl.finditer(text):
        declared.setdefault(match.group(1), []).append(path)

# Deliberate, documented departures from the diagram. Each one is still machine-checked: the replacement must exist in the named type.
RELOCATED_TYPES = {
    "DeviceVerificationService": ("DeviceService", ["EnrollDeviceAsync", "IssueChallengeAsync", "VerifyScanAsync"]),
}
RELOCATED_MEMBERS = {
    ("Device", "requestedAt"): ("Device", "EnrolledAt"),
    ("Instructor", "getApprovedDevices()"): ("DeviceService", "ListMyDevicesAsync"),
    ("UserManagementService", "approveDevice()"): ("DeviceService", "ApproveDeviceAsync"),
    ("UserManagementService", "revokeDevice()"): ("DeviceService", "RevokeDeviceAsync"),
}

def type_text(name):
    return "\n".join(sources[p] for p in declared.get(name, []))

member_re = re.compile(r"^\s*[-+#~]?\s*(?:\{static\}\s*)?(\w+)\s*(\(.*?\))?\s*(?::.*)?$")
type_re = re.compile(r"^\s*(?:abstract\s+class|class|enum|interface)\s+(\w+)")

misses, checked, missing_types, explained, seen_first = [], 0, [], [], set()
for diagram in diagram_files:
    current = None
    for line in diagram.read_text(encoding="utf-8").splitlines():
        stripped = line.strip()
        if not stripped or stripped.startswith("'") or stripped.startswith("@") or stripped.startswith("!") or stripped.startswith("title"):
            continue
        t = type_re.match(stripped)
        if t and stripped.endswith("{"):
            current = t.group(1)
            if current in RELOCATED_TYPES:
                target, identifiers = RELOCATED_TYPES[current]
                if not all(re.search(r"\b" + i + r"\b", type_text(target)) for i in identifiers):
                    missing_types.append((diagram.name, current))
                else:
                    explained.append((current, f"-> {target} ({', '.join(identifiers)})"))
                current = None
            elif current not in declared:
                missing_types.append((diagram.name, current))
                current = None
            continue
        if stripped == "}":
            current = None
            continue
        if current is None or "--" in stripped or "..>" in stripped or "<|" in stripped or "*--" in stripped:
            continue
        m = member_re.match(stripped)
        if not m:
            continue
        name = m.group(1)
        is_operation = m.group(2) is not None
        text = "\n".join(sources[p] for p in declared[current])
        candidates = {name, pascal(name), pascal(name) + "Async"}
        if is_operation:
            for prefix in ("get", "is", "has"):
                if name.startswith(prefix) and len(name) > len(prefix):
                    candidates.add(name[len(prefix):])
                    candidates.add(pascal(name))
        # Conventions: a primary key "<class>Id" is the property Id; UPPER_SNAKE enum values are PascalCase members.
        if name.endswith("Id") and not is_operation and current not in seen_first: candidates.add("Id")   # the first "...Id" attribute is the primary key
        if not is_operation: seen_first.add(current)
        candidates.add(pascal(name.replace("QRCode", "QrCode")) + "Async")
        if name.isupper() or "_" in name: candidates.add("".join(part.capitalize() for part in name.split("_")))
        checked += 1
        label = name + ("()" if is_operation else "")
        if (current, label) in RELOCATED_MEMBERS:
            target, identifier = RELOCATED_MEMBERS[(current, label)]
            if re.search(r"\b" + identifier + r"\b", type_text(target)): explained.append((f"{current}.{label}", f"-> {target}.{identifier}"))
            else: misses.append((diagram.name, current, label))
        elif not any(re.search(r"\b" + re.escape(c) + r"\b", text) for c in candidates):
            misses.append((diagram.name, current, label))

print(f"members checked: {checked}; documented relocations (verified): {len(explained)}; missing types: {len(missing_types)}; unexplained members: {len(misses)}")
for what, where in explained: print("RELOCATED    ", what, where)
for item in missing_types: print("MISSING TYPE ", *item)
for item in misses: print("NOT FOUND    ", *item)
sys.exit(1 if (missing_types or misses) else 0)
