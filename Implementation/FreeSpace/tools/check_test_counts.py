#!/usr/bin/env python3
"""Enforces the project rule: every tested method/class/file has 5..10 test cases.

Input: one or more TSV files written by `TestRunner` (--tsv). A test case is grouped by
(test class, method-name prefix before the first underscore), e.g. DeviceTests.Approve_* -> "DeviceTests.Approve".
Exit code 1 if any group has fewer than 5 or more than 10 cases, or any case did not pass.
"""
import csv
import sys
from collections import defaultdict

MIN_CASES, MAX_CASES = 5, 10


def main(paths):
    groups = defaultdict(list)
    for path in paths:
        with open(path, newline="", encoding="utf-8") as handle:
            for row in csv.DictReader(handle, delimiter="\t", quoting=csv.QUOTE_NONE):
                target = row["method"].split("_", 1)[0]
                groups[(path.split("/")[-1], row["class"], target)].append(row["status"])

    problems = []
    for (suite, cls, target), statuses in sorted(groups.items()):
        count = len(statuses)
        failed = sum(1 for s in statuses if s == "Failed")
        if count < MIN_CASES or count > MAX_CASES:
            problems.append(f"{suite}: {cls}.{target} has {count} cases (allowed {MIN_CASES}-{MAX_CASES})")
        if failed:
            problems.append(f"{suite}: {cls}.{target} has {failed} failing case(s)")

    total_cases = sum(len(v) for v in groups.values())
    print(f"{len(groups)} tested methods/units, {total_cases} test cases, {len(problems)} problem(s).")
    for problem in problems:
        print("  - " + problem)
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
