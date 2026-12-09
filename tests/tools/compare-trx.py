#!/usr/bin/env python3
"""So multiset UnitTestResult giữa hai file TRX.

Đọc testName nguyên từ XML (ElementTree tự unescape). Bảng đổi tên chỉ
thay tiền tố FQN lớp + '.', không đụng phần tham số.
"""

from __future__ import annotations

import argparse
import sys
import xml.etree.ElementTree as ET
from collections import Counter
from pathlib import Path


def local_name(tag: str) -> str:
    return tag.rsplit("}", 1)[-1]


def fail(messages: list[str]) -> None:
    for message in messages:
        print(message)
    sys.exit(1)


def load_rename_map(path: str | None) -> list[tuple[str, str]]:
    if not path:
        return []
    text = Path(path).read_text(encoding="utf-8")
    rules: list[tuple[str, str]] = []
    for line_no, raw in enumerate(text.splitlines(), 1):
        if not raw.strip():
            continue
        if "=>" not in raw:
            fail([f"rename map dòng {line_no} thiếu '=>': {raw}"])
        old, new = raw.split("=>", 1)
        old, new = old.strip(), new.strip()
        if not old or not new:
            fail([f"rename map dòng {line_no} thiếu tên lớp"])
        rules.append((old, new))
    return rules


def load_removed(path: str | None) -> list[str]:
    if not path:
        return []
    removed: list[str] = []
    for line_no, raw in enumerate(Path(path).read_text(encoding="utf-8").splitlines(), 1):
        if not raw.strip():
            continue
        if "|" not in raw:
            fail([f"removed dòng {line_no} thiếu '|': {raw}"])
        name, reason = (part.strip() for part in raw.split("|", 1))
        if not name or not reason:
            fail([f"removed dòng {line_no} thiếu test name hoặc lý do"])
        removed.append(name)
    return removed


def apply_rename(test_name: str, rules: list[tuple[str, str]]) -> str:
    """Ưu tiên tên test đầy đủ, sau đó dùng tiền tố lớp dài nhất khớp."""
    for old, new in rules:
        if test_name == old:
            return new

    best: tuple[str, str] | None = None
    for old, new in rules:
        prefix = old + "."
        if test_name.startswith(prefix) and (best is None or len(prefix) > len(best[0])):
            best = (prefix, new)
    if best is None:
        return test_name
    prefix, new = best
    return new + "." + test_name[len(prefix) :]


def load_results(path: str) -> list[str]:
    file_path = Path(path)
    label = str(file_path)
    if not file_path.is_file():
        fail([f"{label}: không phải file"])
    raw = file_path.read_bytes()
    if len(raw.strip()) == 0:
        fail([f"{label}: file rỗng"])
    try:
        root = ET.fromstring(raw)
    except ET.ParseError as exc:
        fail([f"{label}: XML không hợp lệ ({exc})"])

    results = [el for el in root.iter() if local_name(el.tag) == "UnitTestResult"]
    summaries = [el for el in root.iter() if local_name(el.tag) == "ResultSummary"]
    errors: list[str] = []
    if not summaries:
        errors.append(f"{label}: thiếu ResultSummary")
        fail(errors)

    counters = next(
        (el for el in summaries[0].iter() if local_name(el.tag) == "Counters"),
        None,
    )
    if counters is None:
        fail([f"{label}: thiếu Counters trong ResultSummary"])

    try:
        total = int(counters.attrib["total"])
        executed = int(counters.attrib["executed"])
        passed = int(counters.attrib["passed"])
    except (KeyError, ValueError) as exc:
        fail([f"{label}: Counters thiếu hoặc không phải số ({exc})"])

    if not (total == executed == passed == len(results) and total > 0):
        errors.append(
            f"{label}: ResultSummary lệch "
            f"(total={total}, executed={executed}, passed={passed}, "
            f"UnitTestResult={len(results)})"
        )

    names: list[str] = []
    for el in results:
        outcome = el.attrib.get("outcome")
        name = el.attrib.get("testName")
        if name is None:
            errors.append(f"{label}: UnitTestResult thiếu testName")
            continue
        if outcome != "Passed":
            errors.append(f"{label}: outcome {outcome} cho {name}")
        names.append(name)

    if errors:
        fail(errors)
    return names


def compare(baseline: list[str], current: list[str]) -> list[str]:
    base_counts = Counter(baseline)
    current_counts = Counter(current)
    missing: list[str] = []
    for name, count in base_counts.items():
        deficit = count - current_counts.get(name, 0)
        if deficit > 0:
            missing.extend([name] * deficit)
    return missing


def main() -> None:
    parser = argparse.ArgumentParser(description="So kết quả TRX theo multiset testName")
    parser.add_argument("--baseline", required=True)
    parser.add_argument("--current", required=True)
    parser.add_argument("--rename-map")
    parser.add_argument("--removed", help="danh sách test được phép xóa, mỗi dòng FQN | lý do")
    args = parser.parse_args()

    rules = load_rename_map(args.rename_map)
    removed = load_removed(args.removed)
    baseline = [apply_rename(name, rules) for name in load_results(args.baseline)]
    current = load_results(args.current)
    if removed:
        baseline_counts = Counter(baseline)
        current_counts = Counter(current)
        removed_counts = Counter(removed)
        invalid = [name for name, count in removed_counts.items() if count > baseline_counts.get(name, 0)]
        still_present = [name for name in removed_counts if current_counts.get(name, 0)]
        if invalid:
            fail(["removed test không có trong baseline:", *invalid])
        if still_present:
            fail(["removed test vẫn còn trong current:", *still_present])
        baseline = [name for name in baseline if name not in removed_counts]
    missing = compare(baseline, current)
    if missing:
        print("thiếu kết quả của baseline:")
        for name in missing:
            print(name)
        sys.exit(1)


if __name__ == "__main__":
    main()
