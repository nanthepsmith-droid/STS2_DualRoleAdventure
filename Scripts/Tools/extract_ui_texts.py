#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""把用户可见文案抽成「待人工改写」清单（markdown）。

用法：
    python Scripts/Tools/extract_ui_texts.py --out ..\\maintenance-docs\\文案精简-待人工改写.md
    python Scripts/Tools/extract_ui_texts.py --out _tmp_ui_texts.md --min-zh 40

口径（2026-12-12 用户拍板）：P2.5「文案人工精简」= **真人改写**，AI 只出清单、不代改文案。
清单每条给：序号 / 位置（文件:行）/ 原文（中）/ 原文（英）/ 空的「改写（中）」「改写（英）」。
用户填完后由 AI 按序号回填（回填脚本的坑见 skill `references/local-multicontrol-pitfalls.md` 坑 AH）。

覆盖：
  - `Scripts/UI/LocalWakuuConfigSubmenu.cs`：设置页每一行的说明（标题 + 描述成对抽）
  - `Scripts/Runtime/LocalModText.cs`：遗物 / 状态 / 卡牌 / 休息处选项 / 提示语

只读源码、不联网、不改任何文件（除了 --out 指定的输出）。
"""
from __future__ import annotations

import argparse
import io
import os
import re
import sys


def _unescape(text: str) -> str:
    text = text.replace("\\\\", "\x00")
    text = text.replace('\\"', '"').replace("\\n", "\n").replace("\\t", "\t")
    return text.replace("\x00", "\\")


def _parse_selects(path: str, pattern: str):
    source = io.open(path, encoding="utf-8").read()
    calls = []
    for match in re.finditer(pattern, source):
        i = match.end() - 1
        depth = 0
        args, current = [], []
        in_string = escaped = False
        end = i
        while i < len(source):
            ch = source[i]
            if in_string:
                if escaped:
                    current.append(ch)
                    escaped = False
                elif ch == "\\":
                    escaped = True
                    current.append(ch)
                elif ch == '"':
                    in_string = False
                    current.append(ch)
                else:
                    current.append(ch)
            else:
                if ch == '"':
                    in_string = True
                    current.append(ch)
                elif ch == "(":
                    depth += 1
                    if depth > 1:
                        current.append(ch)
                elif ch == ")":
                    depth -= 1
                    if depth == 0:
                        args.append("".join(current))
                        end = i
                        break
                    current.append(ch)
                elif ch == "," and depth == 1:
                    args.append("".join(current))
                    current = []
                else:
                    current.append(ch)
            i += 1
        if len(args) >= 2:
            zh = _unescape("".join(re.findall(r'"((?:[^"\\]|\\.)*)"', args[0])))
            en = _unescape("".join(re.findall(r'"((?:[^"\\]|\\.)*)"', args[1])))
            calls.append(
                {
                    "start": match.start(),
                    "end": end,
                    "line": source.count("\n", 0, match.start()) + 1,
                    "zh": zh,
                    "en": en,
                }
            )
    return source, calls


def _settings_rows(path: str, min_zh: int):
    source, calls = _parse_selects(path, r"LocalModText\.Select\s*\(")
    rows, seen = [], set()
    for index, call in enumerate(calls):
        if index == 0:
            continue
        gap = source[calls[index - 1]["end"] + 1 : call["start"]]
        if not re.fullmatch(r"[\s,]*", gap):
            continue  # 前一个 Select 不是本行的标题
        if len(call["zh"]) < min_zh:
            continue
        title = calls[index - 1]["zh"]
        key = (title, call["zh"])
        if key in seen:
            continue
        seen.add(key)
        rows.append({**call, "title": title})
    return rows


def _field_texts(path: str, min_zh: int):
    source, calls = _parse_selects(path, r"(?<![.\w])Select\s*\(")
    rows, seen = [], set()
    for call in calls:
        found = None
        for match in re.finditer(r"public static string (\w+)\s*(?:=>|\()", source[: call["start"]]):
            found = match
        name = found.group(1) if found else "?"
        if len(call["zh"]) < min_zh or name.endswith("Title"):
            continue
        if call["zh"] in seen:
            continue
        seen.add(call["zh"])
        rows.append({**call, "name": name})
    return rows


def _write_block(handle, heading: str, location: str, zh: str, en: str):
    handle.write(f"### {heading}\n\n")
    handle.write(f"位置：`{location}`　中 {len(zh)} 字 / 英 {len(en)} 字\n\n")
    for label, text in (("原文（中）", zh), ("原文（英）", en)):
        handle.write(f"**{label}**\n\n")
        for line in text.split("\n"):
            handle.write(f"> {line}\n")
        handle.write("\n")
        if label == "原文（中）":
            handle.write("**改写（中）**\n\n>\n\n")
        else:
            handle.write("**改写（英）**\n\n>\n\n")
    handle.write("---\n\n")


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description="抽取用户可见文案为待人工改写清单")
    parser.add_argument("--repo", default=".", help="仓库根目录（默认当前目录）")
    parser.add_argument("--out", required=True, help="输出 markdown 路径")
    parser.add_argument("--min-zh", type=int, default=40, help="设置页只抽 >= 这个中文字数的描述")
    parser.add_argument("--min-zh-text", type=int, default=20, help="LocalModText 只抽 >= 这个中文字数")
    args = parser.parse_args(argv)

    cfg_path = os.path.join(args.repo, "Scripts", "UI", "LocalWakuuConfigSubmenu.cs")
    txt_path = os.path.join(args.repo, "Scripts", "Runtime", "LocalModText.cs")
    if not os.path.isfile(cfg_path) or not os.path.isfile(txt_path):
        print(f"找不到源码：{cfg_path} / {txt_path}", file=sys.stderr)
        return 2

    settings = _settings_rows(cfg_path, args.min_zh)
    texts = _field_texts(txt_path, args.min_zh_text)

    os.makedirs(os.path.dirname(os.path.abspath(args.out)), exist_ok=True)
    with io.open(args.out, "w", encoding="utf-8", newline="\n") as handle:
        handle.write("# 文案精简 · 待人工改写\n\n")
        handle.write("> 用法：每条在「改写（中）」/「改写（英）」下面直接写替换文案（可多行）。**留空 = 不改这条**。\n")
        handle.write("> 只写中文也行，英文由 AI 按新中文另译；两边都写就按你写的用。\n")
        handle.write(f"> 共 {len(settings) + len(texts)} 条（设置页 {len(settings)} / 其它描述 {len(texts)}），按源码顺序排。\n\n")
        handle.write("---\n\n## 一、设置页\n\n")
        for index, row in enumerate(settings, 1):
            _write_block(
                handle,
                f'{index}. 设置页 · 「{row["title"]}」',
                f"{cfg_path}:{row['line']}",
                row["zh"],
                row["en"],
            )
        handle.write("\n## 二、遗物 / 状态 / 卡牌 / 休息处选项 / 提示语\n\n")
        for index, row in enumerate(texts, 1):
            _write_block(
                handle,
                f'S{index}. `{row["name"]}`',
                f"{txt_path}:{row['line']}",
                row["zh"],
                row["en"],
            )

    print(f"已生成: {args.out} （设置页 {len(settings)} 条 / 其它 {len(texts)} 条）")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
