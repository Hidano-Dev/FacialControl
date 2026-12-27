#!/usr/bin/env python3
"""リポジトリの構造を Unity なしで検査する。

検査は 2 つ。

1. ファイルの大きさ(減る方向だけ許す)
   `FacialControl/Packages/com.hidano.facialcontrol*/` の `Runtime/` と `Editor/` にある
   テスト以外の `.cs` は 1 ファイル 500 行まで。いま超えているファイルは
   `scripts/structure/oversize-files.txt` に「パス 許す行数」で載せる。
   一覧に無いファイルが 500 行を超えた、または一覧にあるファイルが許す行数を超えたら失敗。

2. 消した型の復活
   `scripts/structure/removed-types.txt` に載せた名前の class / struct / interface /
   enum / record が `FacialControl/Packages/` のどこかで宣言されていたら失敗。
   コメントと文字列リテラルの中は見ない。`@Name` の逐語的識別子も同じ名前として扱う。

使い方:
    python3 scripts/check_structure.py            # 検査する(失敗なら終了コード 1)
    python3 scripts/check_structure.py --update   # 大きさの一覧を書き直す(行数は下げるだけ)

`--update` は、一覧にあるファイルの許す行数を現在の行数まで下げ、500 行以下になった
ファイルと存在しなくなったファイルを一覧から消す。許す行数を上げることも、一覧に無い
ファイルを足すこともしない。新しく 500 行を超えるファイルを意図して一覧に足すときだけ
`--update --accept-new` を使う(レビューで理由を説明すること)。

標準ライブラリだけで動く(python3.8 以降)。パスは `/` 区切りで扱い、Windows と Linux で
同じ結果になる。
"""

from __future__ import annotations

import argparse
import re
import sys
from dataclasses import dataclass, field
from pathlib import Path
from typing import Dict, Iterable, List, Optional, Tuple

MAX_LINES = 500
PACKAGES_DIR = "FacialControl/Packages"
SIZE_PACKAGE_PREFIX = "com.hidano.facialcontrol"
SIZE_SOURCE_DIRS = ("Runtime", "Editor")
TEST_DIR_NAMES = frozenset({"Tests"})
OVERSIZE_LIST = "scripts/structure/oversize-files.txt"
REMOVED_TYPES_LIST = "scripts/structure/removed-types.txt"
TYPE_KEYWORDS = ("class", "struct", "interface", "enum", "record")

OVERSIZE_HEADER = (
    "# 500 行を超えてよいファイルと、その許す行数(scripts/check_structure.py)。\n"
    "# 書式: <リポジトリ直下からのパス(/ 区切り)> <許す行数>\n"
    "# 行数は下げるだけ。`python3 scripts/check_structure.py --update` で書き直す。\n"
)


@dataclass
class Result:
    errors: List[str] = field(default_factory=list)
    warnings: List[str] = field(default_factory=list)

    @property
    def ok(self) -> bool:
        return not self.errors


# ---------------------------------------------------------------------------
# 共通
# ---------------------------------------------------------------------------


def count_lines(data: bytes) -> int:
    """空行を含む行数。改行コード(LF / CRLF)によらない。末尾に改行が無い最終行も数える。"""
    if not data:
        return 0
    n = data.count(b"\n")
    if not data.endswith(b"\n"):
        n += 1
    return n


def rel_posix(path: Path, root: Path) -> str:
    return path.relative_to(root).as_posix()


def _read_list_lines(path: Path) -> Iterable[Tuple[int, str]]:
    if not path.is_file():
        return []
    text = path.read_text(encoding="utf-8-sig")
    out = []
    for lineno, raw in enumerate(text.splitlines(), start=1):
        line = raw.strip()
        if not line or line.startswith("#"):
            continue
        out.append((lineno, line))
    return out


# ---------------------------------------------------------------------------
# 1. ファイルの大きさ
# ---------------------------------------------------------------------------


def iter_size_targets(root: Path) -> List[Path]:
    """大きさの検査対象(パッケージの Runtime / Editor のテスト以外の .cs)。"""
    packages = root / PACKAGES_DIR
    if not packages.is_dir():
        return []
    files: List[Path] = []
    for pkg in sorted(packages.iterdir()):
        if not pkg.is_dir() or not pkg.name.startswith(SIZE_PACKAGE_PREFIX):
            continue
        for sub in SIZE_SOURCE_DIRS:
            base = pkg / sub
            if not base.is_dir():
                continue
            for cs in base.rglob("*.cs"):
                if not cs.is_file():
                    continue
                parts = cs.relative_to(base).parts[:-1]
                if any(p in TEST_DIR_NAMES for p in parts):
                    continue
                files.append(cs)
    return sorted(files, key=lambda p: rel_posix(p, root))


def measure_sizes(root: Path) -> Dict[str, int]:
    return {rel_posix(p, root): count_lines(p.read_bytes()) for p in iter_size_targets(root)}


def load_oversize_list(path: Path) -> Tuple[Dict[str, int], List[str]]:
    """一覧を読む。戻り値は (パス → 許す行数, 書式エラー)。"""
    allowed: Dict[str, int] = {}
    errors: List[str] = []
    for lineno, line in _read_list_lines(path):
        parts = line.rsplit(None, 1)
        if len(parts) != 2 or not parts[1].isdigit():
            errors.append(f"{path.name}:{lineno}: 「パス 行数」の形ではない: {line}")
            continue
        rel = parts[0].replace("\\", "/")
        if rel in allowed:
            errors.append(f"{path.name}:{lineno}: 同じパスが 2 回ある: {rel}")
            continue
        allowed[rel] = int(parts[1])
    return allowed, errors


def write_oversize_list(path: Path, allowed: Dict[str, int]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    body = "".join(f"{rel} {allowed[rel]}\n" for rel in sorted(allowed))
    with path.open("w", encoding="utf-8", newline="\n") as f:
        f.write(OVERSIZE_HEADER + body)


def check_sizes(root: Path, list_path: Path, max_lines: int = MAX_LINES) -> Result:
    result = Result()
    sizes = measure_sizes(root)
    allowed, fmt_errors = load_oversize_list(list_path)
    result.errors.extend(fmt_errors)

    for rel, lines in sizes.items():
        if rel in allowed:
            limit = allowed[rel]
            if lines > limit:
                result.errors.append(
                    f"{rel}: {lines} 行。一覧で許す {limit} 行を超えた(一覧の行数は上げない。ファイルを分ける)"
                )
            elif lines < limit:
                result.warnings.append(
                    f"{rel}: {lines} 行に減った(一覧は {limit} 行)。`--update` で一覧を下げられる"
                )
        elif lines > max_lines:
            result.errors.append(
                f"{rel}: {lines} 行。上限 {max_lines} 行を超えた(一覧に無いファイル)"
            )

    for rel in sorted(allowed):
        if rel not in sizes:
            result.warnings.append(f"{rel}: 一覧にあるが対象のファイルが無い。`--update` で一覧から消せる")
    return result


def update_oversize_list(
    root: Path, list_path: Path, max_lines: int = MAX_LINES, accept_new: bool = False
) -> Tuple[Dict[str, int], List[str]]:
    """一覧を書き直す。許す行数は下げるだけ。戻り値は (新しい一覧, 変更の説明)。

    一覧の書式エラーがあるときは書き直さず ValueError を投げる。
    """
    sizes = measure_sizes(root)
    allowed, fmt_errors = load_oversize_list(list_path)
    if fmt_errors:
        raise ValueError("\n".join(fmt_errors))

    new: Dict[str, int] = {}
    changes: List[str] = []
    for rel, limit in sorted(allowed.items()):
        if rel not in sizes:
            changes.append(f"消した(ファイルが無い): {rel}")
            continue
        lines = sizes[rel]
        if lines <= max_lines:
            changes.append(f"消した({lines} 行で上限以下): {rel}")
            continue
        lowered = min(limit, lines)
        if lowered < limit:
            changes.append(f"下げた {limit} → {lowered}: {rel}")
        new[rel] = lowered
    if accept_new:
        for rel, lines in sizes.items():
            if rel not in allowed and lines > max_lines:
                new[rel] = lines
                changes.append(f"足した({lines} 行): {rel}")
    write_oversize_list(list_path, new)
    return new, changes


# ---------------------------------------------------------------------------
# 2. 消した型の復活
# ---------------------------------------------------------------------------

_IDENT = re.compile(r"^[A-Za-z_][A-Za-z0-9_]*$")


def load_removed_types(path: Path) -> Tuple[List[str], List[str]]:
    names: List[str] = []
    errors: List[str] = []
    seen = set()
    for lineno, line in _read_list_lines(path):
        if not _IDENT.match(line):
            errors.append(f"{path.name}:{lineno}: 型の名前ではない: {line}")
            continue
        if line in seen:
            errors.append(f"{path.name}:{lineno}: 同じ名前が 2 回ある: {line}")
            continue
        seen.add(line)
        names.append(line)
    return names, errors


def _string_prefix_len(src: str, i: int) -> int:
    """i から文字列リテラルが始まるなら、開きの `"` までの接頭辞の長さ(`"` 自身を含む)。始まらなければ 0。"""
    for prefix in ('"', '@"', '$"', '$@"', '@$"'):
        if src.startswith(prefix, i):
            return len(prefix)
    return 0


def _end_of_line_comment(src: str, i: int) -> int:
    j = src.find("\n", i)
    return len(src) if j < 0 else j


def _end_of_block_comment(src: str, i: int) -> int:
    j = src.find("*/", i + 2)
    return len(src) if j < 0 else j + 2


def _end_of_char(src: str, i: int) -> int:
    """src[i] は `'`。閉じの `'` の次の位置を返す(行末で打ち切る)。"""
    n = len(src)
    j = i + 1
    while j < n:
        c = src[j]
        if c == "\\":
            j += 2
            continue
        if c == "'":
            return j + 1
        if c == "\n":
            return j
        j += 1
    return n


def _end_of_string(src: str, i: int) -> int:
    """i から始まる文字列リテラルの、閉じの `"` の次の位置を返す。

    補間文字列の `{...}` は式として読み(中の文字列・文字・コメント・括弧の入れ子を辿る)、
    `{{` / `}}` はエスケープとして扱う。逐語的でない文字列は行末で打ち切る。
    """
    n = len(src)
    plen = _string_prefix_len(src, i)
    prefix = src[i : i + plen]
    verbatim = "@" in prefix
    interpolated = "$" in prefix
    j = i + plen
    while j < n:
        c = src[j]
        if interpolated and c == "{":
            if j + 1 < n and src[j + 1] == "{":
                j += 2
                continue
            j = _end_of_hole(src, j + 1)
            continue
        if interpolated and c == "}" and j + 1 < n and src[j + 1] == "}":
            j += 2
            continue
        if c == '"':
            if verbatim and j + 1 < n and src[j + 1] == '"':
                j += 2
                continue
            return j + 1
        if not verbatim and c == "\\":
            j += 2
            continue
        if not verbatim and c == "\n":
            return j
        j += 1
    return n


def _end_of_hole(src: str, i: int) -> int:
    """補間の `{` の次(i)から、対応する `}` の次の位置を返す。"""
    n = len(src)
    depth = 0
    j = i
    while j < n:
        c = src[j]
        if src.startswith("//", j):
            j = _end_of_line_comment(src, j)
        elif src.startswith("/*", j):
            j = _end_of_block_comment(src, j)
        elif _string_prefix_len(src, j):
            j = _end_of_string(src, j)
        elif c == "'":
            j = _end_of_char(src, j)
        elif c in "([{":
            depth += 1
            j += 1
        elif c in ")]}":
            if c == "}" and depth == 0:
                return j + 1
            depth = max(0, depth - 1)
            j += 1
        else:
            j += 1
    return n


def strip_comments_and_strings(src: str) -> str:
    """コメントと文字列・文字リテラルの中身を空白に置き換える(改行は残す)。

    通常の文字列 "..."、逐語的文字列 @"..."(`""` でエスケープ)、補間文字列 $"..." / $@"..." / @$"..."
    (`{}` の中の式は入れ子の文字列ごと辿り、`{{` `}}` はエスケープ)、文字リテラル '.'、
    行コメント //、ブロックコメント /* */ を扱う。補間の `{}` の中も文字列として潰す
    (型宣言がそこに現れることはないため)。C# 11 の生文字列リテラル(\"\"\")は扱わない。
    """
    out: List[str] = []
    i = 0
    n = len(src)

    def blank(s: str) -> str:
        return "".join("\n" if c == "\n" else " " for c in s)

    while i < n:
        if src.startswith("//", i):
            j = _end_of_line_comment(src, i)
        elif src.startswith("/*", i):
            j = _end_of_block_comment(src, i)
        elif _string_prefix_len(src, i):
            j = _end_of_string(src, i)
        elif src[i] == "'":
            j = _end_of_char(src, i)
        else:
            out.append(src[i])
            i += 1
            continue
        out.append(blank(src[i:j]))
        i = j
    return "".join(out)


def find_type_declarations(src: str, names: Iterable[str]) -> List[Tuple[int, str, str]]:
    """src の中で names の型宣言を探す。戻り値は (行番号, キーワード, 名前)。"""
    names = list(names)
    if not names:
        return []
    code = strip_comments_and_strings(src)
    pattern = re.compile(
        r"(?<![A-Za-z0-9_@])(" + "|".join(TYPE_KEYWORDS) + r")\s+@?("
        + "|".join(re.escape(nm) for nm in sorted(names, key=len, reverse=True))
        + r")(?![A-Za-z0-9_])"
    )
    hits = []
    for m in pattern.finditer(code):
        lineno = code.count("\n", 0, m.start()) + 1
        hits.append((lineno, m.group(1), m.group(2)))
    return hits


def check_removed_types(root: Path, list_path: Path) -> Result:
    result = Result()
    names, fmt_errors = load_removed_types(list_path)
    result.errors.extend(fmt_errors)
    if not names:
        return result
    packages = root / PACKAGES_DIR
    if not packages.is_dir():
        return result
    for cs in sorted(packages.rglob("*.cs"), key=lambda p: rel_posix(p, root)):
        if not cs.is_file():
            continue
        src = cs.read_bytes().decode("utf-8-sig", errors="replace")
        for lineno, kw, name in find_type_declarations(src, names):
            result.errors.append(
                f"{rel_posix(cs, root)}:{lineno}: 消した型 {name} が {kw} として宣言されている"
            )
    return result


# ---------------------------------------------------------------------------
# CLI
# ---------------------------------------------------------------------------


def default_root() -> Path:
    return Path(__file__).resolve().parent.parent


def main(argv: Optional[List[str]] = None) -> int:
    parser = argparse.ArgumentParser(description="ファイルの大きさと消した型の復活を検査する")
    parser.add_argument("--root", type=Path, default=None, help="リポジトリ直下(既定: このスクリプトの 1 つ上)")
    parser.add_argument("--update", action="store_true", help="大きさの一覧を書き直す(行数は下げるだけ)")
    parser.add_argument(
        "--accept-new",
        action="store_true",
        help="--update と併用。一覧に無い 500 行超えのファイルを一覧に足す",
    )
    args = parser.parse_args(argv)
    if args.accept_new and not args.update:
        parser.error("--accept-new は --update と一緒に使う")

    root = (args.root or default_root()).resolve()
    oversize_path = root / OVERSIZE_LIST
    removed_path = root / REMOVED_TYPES_LIST

    if args.update:
        try:
            new, changes = update_oversize_list(root, oversize_path, accept_new=args.accept_new)
        except ValueError as e:
            print(f"一覧に書式エラーがあるので書き直さない:\n{e}", file=sys.stderr)
            return 1
        for line in changes:
            print(line)
        print(f"{OVERSIZE_LIST}: {len(new)} 件")

    size_result = check_sizes(root, oversize_path)
    type_result = check_removed_types(root, removed_path)

    for w in size_result.warnings + type_result.warnings:
        print(f"注意: {w}")
    errors = size_result.errors + type_result.errors
    for e in errors:
        print(f"失敗: {e}", file=sys.stderr)
    if errors:
        print(f"構造チェック: 失敗 {len(errors)} 件", file=sys.stderr)
        return 1
    print("構造チェック: 成功")
    return 0


if __name__ == "__main__":
    sys.exit(main())
