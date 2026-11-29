#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""视觉闸卡口二：评图过闸台账五维评分校验。

用法：python3 check-visual-ledger.py <评分记录.md> [更多台账...]
规则：台账表格中结论为「过」的行，必须带五维评分（视觉层次/信息密度/
配色/可发现性/状态反馈，各 1–10）与竞品基准分；缺评分不判过。
"""
import re
import sys

# 五维表头特征（至少命中 4 个维度词才算评分表）
DIM_WORDS = ("层次", "密度", "配色", "可发现", "反馈")
SCORE = re.compile(r"\b(\d{1,2})\b")
# 结论列判「过」：单独「过」或加粗「过」，不含 部分过/不过/待
PASS_CELL = re.compile(r"^\*{0,2}过\*{0,2}$")


def split_row(line: str) -> list[str]:
    return [c.strip() for c in line.strip().strip("|").split("|")]


def check(path: str) -> list[str]:
    problems = []
    try:
        with open(path, encoding="utf-8") as f:
            lines = f.readlines()
    except OSError as e:
        return [f"{path}: 无法读取（{e}）"]

    header_cols = -1
    in_score_table = False
    for no, raw in enumerate(lines, 1):
        if set(raw.strip()) <= set("|-: "):
            continue
        cells = split_row(raw)
        if len(cells) >= 5 and sum(w in raw for w in DIM_WORDS) >= 4:
            in_score_table = True
            header_cols = len(cells)
            continue
        if not in_score_table or not raw.strip().startswith("|"):
            continue
        if len(cells) != header_cols:
            continue
        verdict = cells[-1]
        if PASS_CELL.match(verdict):
            nums = [int(m.group(1)) for c in cells[:-1] for m in SCORE.finditer(c)]
            dims = [n for n in nums if 1 <= n <= 10]
            # 五维分（1–10）至少 5 个，另须有竞品基准分（可为任意数值，如 34/35）
            if len(dims) < 5 or len(nums) < 6:
                problems.append(
                    f"{path}:{no}: 结论为「过」但五维评分/竞品基准不足"
                    f"（维度分 {len(dims)}/5，总分值 {len(nums)}）——缺评分不判过")
    return problems


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        print("用法: check-visual-ledger.py <评分记录.md> [...]", file=sys.stderr)
        return 2
    all_problems = []
    for p in argv[1:]:
        all_problems.extend(check(p))
    if all_problems:
        print("视觉闸卡口二：不通过")
        for x in all_problems:
            print(" -", x)
        return 1
    print(f"视觉闸卡口二：通过（{len(argv) - 1} 份台账中「过」的行均带五维评分与竞品基准）")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
