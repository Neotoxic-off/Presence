"""Prints line and branch coverage overall, per namespace and per file from the newest cobertura report."""
import glob
import os
import sys
import xml.etree.ElementTree as ElementTree
from collections import defaultdict

SHOW_FILES = "--files" in sys.argv
SHOW_MISSES = "--misses" in sys.argv


def newest_report() -> str:
    reports = glob.glob(os.path.join(os.path.dirname(__file__), "TestResults", "*", "coverage.cobertura.xml"))
    if not reports:
        sys.exit("no coverage.cobertura.xml under TestResults/")
    return max(reports, key=os.path.getmtime)


def percent(hit: int, total: int) -> str:
    return f"{100 * hit / total:5.1f}%" if total else "  n/a "


def main() -> None:
    root = ElementTree.parse(newest_report()).getroot()
    lines: dict[str, dict[str, list[int]]] = defaultdict(lambda: defaultdict(lambda: [0, 0, 0, 0]))
    misses: dict[str, set[int]] = defaultdict(set)
    seen: set[tuple[str, str]] = set()

    for class_node in root.iter("class"):
        file_name = class_node.get("filename", "")
        # one folder per namespace in this project
        folder = os.path.basename(os.path.dirname(file_name.replace("\\", "/")))
        namespace = f"Presence.{folder}" if folder and folder != "backend" else "Presence"
        for line in class_node.iter("line"):
            key = (file_name, line.get("number", ""))
            if key in seen:
                continue
            seen.add(key)
            counts = lines[namespace][file_name]
            counts[1] += 1
            if int(line.get("hits", "0")) > 0:
                counts[0] += 1
            else:
                misses[file_name].add(int(line.get("number", "0")))
            condition = line.get("condition-coverage")
            if condition:
                covered, total = condition.split("(")[1].rstrip(")").split("/")
                counts[2] += int(covered)
                counts[3] += int(total)

    overall = [0, 0, 0, 0]
    for namespace in sorted(lines):
        totals = [sum(values) for values in zip(*lines[namespace].values())]
        overall = [a + b for a, b in zip(overall, totals)]
        print(f"{namespace:32} line {percent(totals[0], totals[1])}  branch {percent(totals[2], totals[3])}")
        if SHOW_FILES:
            for file_name, counts in sorted(lines[namespace].items()):
                print(f"    {os.path.basename(file_name):30} line {percent(counts[0], counts[1])}"
                      f"  branch {percent(counts[2], counts[3])}")
    print(f"{'OVERALL':32} line {percent(overall[0], overall[1])}  branch {percent(overall[2], overall[3])}")

    if SHOW_MISSES:
        for file_name in sorted(misses):
            numbers = sorted(misses[file_name])
            ranges: list[str] = []
            start = previous = numbers[0]
            for number in numbers[1:] + [None]:
                if number is not None and number == previous + 1:
                    previous = number
                    continue
                ranges.append(f"{start}" if start == previous else f"{start}-{previous}")
                if number is not None:
                    start = previous = number
            print(f"{os.path.basename(file_name)}: {','.join(ranges)}")


if __name__ == "__main__":
    main()
