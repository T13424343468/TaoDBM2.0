#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""视觉闸卡口一：云测回执视觉模型比对校验。

用法：python3 check-visual-receipt.py <回执文件.md> [更多回执...]
规则：每份云测回执必须含「视觉模型比对」段，段内须有逐页结论行
（页标识 + 过/不过/部分过）。缺段或缺逐页结论即判未测完，退出码 1。
"""
import re
import sys

SECTION = re.compile(r"视觉模型比对")
# 逐页结论行：行内同时出现页标识与判定词
PAGE_LINE = re.compile(r"(U\d+|tour-[a-z]+-\d+|[^\s|]*页[^\s|]*)[^\n]*(过|不过|部分过)")
VERDICT = re.compile(r"(?<!部)过|不过|部分过")


def check(path: str) -> list[str]:
    problems = []
    try:
        with open(path, encoding="utf-8") as f:
            text = f.read()
    except OSError as e:
        return [f"{path}: 无法读取（{e}）"]
    if not SECTION.search(text):
        problems.append(f"{path}: 缺「视觉模型比对」段——按制度整轮未测完")
        return problems
    lines = [ln for ln in text.splitlines() if PAGE_LINE.search(ln)]
    if not lines:
        problems.append(f"{path}: 有比对段但无逐页结论行——缺覆盖账，不算测完")
    return problems


def main(argv: list[str]) -> int:
    if len(argv) < 2:
        print("用法: check-visual-receipt.py <回执.md> [...]", file=sys.stderr)
        return 2
    all_problems = []
    for p in argv[1:]:
        all_problems.extend(check(p))
    if all_problems:
        print("视觉闸卡口一：不通过")
        for x in all_problems:
            print(" -", x)
        return 1
    print(f"视觉闸卡口一：通过（{len(argv) - 1} 份回执均含视觉模型比对与逐页结论）")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
