#!/usr/bin/env python3
"""Checks the Free Space client test suite against the project rule: 5 to 10 test cases per describe block
(one block per function, class or functionality) and no failures.

Usage: python3 tools/check_js_test_counts.py [tests/FreeSpace.Web.Client.Tests]
Runs every core/*.test.js with node's TAP reporter and counts the cases directly under each top-level describe.
"""
import re
import subprocess
import sys
from pathlib import Path

MIN_CASES, MAX_CASES = 5, 10
root = Path(sys.argv[1] if len(sys.argv) > 1 else "tests/FreeSpace.Web.Client.Tests")
problems, groups, cases, failures = [], 0, 0, 0

for test_file in sorted(root.glob("core/*.test.js")):
    run = subprocess.run(["node", "--test", "--test-reporter=tap", str(test_file.relative_to(root))],
                         cwd=root, capture_output=True, text=True, timeout=300)
    current, counts = None, {}
    for line in run.stdout.splitlines():
        top = re.match(r"^# Subtest: (.*)$", line)
        if top:
            current = top.group(1)
            counts.setdefault(current, 0)
            continue
        case = re.match(r"^    (not )?ok \d+ - ", line)
        if case and current is not None:
            counts[current] += 1
            cases += 1
            if case.group(1):
                failures += 1
                problems.append(f"{test_file.name} :: {current}: a case FAILED")
    for name, count in counts.items():
        groups += 1
        if not MIN_CASES <= count <= MAX_CASES:
            problems.append(f"{test_file.name} :: {name}: {count} cases (need {MIN_CASES}-{MAX_CASES})")

print(f"{groups} groups, {cases} cases, {failures} failures")
for problem in problems:
    print("PROBLEM:", problem)
sys.exit(1 if problems else 0)
