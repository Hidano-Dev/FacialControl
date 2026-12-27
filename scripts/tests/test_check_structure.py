"""scripts/check_structure.py のテスト(Unity 不要)。

実行: python3 -m unittest discover -s scripts/tests
"""

from __future__ import annotations

import io
import sys
import tempfile
import unittest
from contextlib import redirect_stderr, redirect_stdout
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))

import check_structure as cs  # noqa: E402

CORE = "FacialControl/Packages/com.hidano.facialcontrol"
OSC = "FacialControl/Packages/com.hidano.facialcontrol.osc"


class _RepoFixture(unittest.TestCase):
    """一時ディレクトリにリポジトリの形を作る。"""

    def setUp(self) -> None:
        self._tmp = tempfile.TemporaryDirectory()
        self.root = Path(self._tmp.name)
        self.oversize = self.root / cs.OVERSIZE_LIST
        self.removed = self.root / cs.REMOVED_TYPES_LIST
        self.removed.parent.mkdir(parents=True, exist_ok=True)
        self.removed.write_text("# 空\n", encoding="utf-8")

    def tearDown(self) -> None:
        self._tmp.cleanup()

    def write_cs(self, rel: str, lines: int = 1, text: str | None = None, crlf: bool = False) -> None:
        path = self.root / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        if text is None:
            nl = "\r\n" if crlf else "\n"
            text = nl.join(f"// {i}" for i in range(lines)) + nl
        path.write_bytes(text.encode("utf-8"))

    def write_oversize(self, entries: dict) -> None:
        cs.write_oversize_list(self.oversize, entries)

    def run_main(self, *args: str) -> int:
        out, err = io.StringIO(), io.StringIO()
        with redirect_stdout(out), redirect_stderr(err):
            code = cs.main(["--root", str(self.root), *args])
        self.stdout, self.stderr = out.getvalue(), err.getvalue()
        return code


class CountLinesTests(unittest.TestCase):
    def test_CountLines_LfCrlfAndNoTrailingNewline_CountsSame(self) -> None:
        self.assertEqual(cs.count_lines(b"a\nb\n"), 2)
        self.assertEqual(cs.count_lines(b"a\r\nb\r\n"), 2)
        self.assertEqual(cs.count_lines(b"a\nb"), 2)
        self.assertEqual(cs.count_lines(b"a\n\n\n"), 3)
        self.assertEqual(cs.count_lines(b""), 0)


class SizeCheckTests(_RepoFixture):
    def test_CheckSizes_UnlistedFileOverLimit_Fails(self) -> None:
        self.write_cs(f"{CORE}/Runtime/Big.cs", lines=501)
        result = cs.check_sizes(self.root, self.oversize)
        self.assertFalse(result.ok)
        self.assertIn(f"{CORE}/Runtime/Big.cs", result.errors[0])

    def test_CheckSizes_UnlistedFileAtLimit_Passes(self) -> None:
        self.write_cs(f"{CORE}/Editor/Edge.cs", lines=500)
        self.assertTrue(cs.check_sizes(self.root, self.oversize).ok)

    def test_CheckSizes_CrlfFileOverLimit_FailsSameAsLf(self) -> None:
        self.write_cs(f"{CORE}/Runtime/Crlf.cs", lines=501, crlf=True)
        self.assertFalse(cs.check_sizes(self.root, self.oversize).ok)

    def test_CheckSizes_ListedFileGrewPastAllowed_Fails(self) -> None:
        rel = f"{OSC}/Runtime/Listed.cs"
        self.write_cs(rel, lines=801)
        self.write_oversize({rel: 800})
        result = cs.check_sizes(self.root, self.oversize)
        self.assertFalse(result.ok)
        self.assertIn("800", result.errors[0])

    def test_CheckSizes_ListedFileWithinAllowed_Passes(self) -> None:
        rel = f"{OSC}/Runtime/Listed.cs"
        self.write_cs(rel, lines=700)
        self.write_oversize({rel: 800})
        result = cs.check_sizes(self.root, self.oversize)
        self.assertTrue(result.ok)
        self.assertTrue(any("--update" in w for w in result.warnings))

    def test_CheckSizes_TestsSamplesAndOtherPackages_AreIgnored(self) -> None:
        self.write_cs(f"{CORE}/Tests/EditMode/BigTests.cs", lines=900)
        self.write_cs(f"{CORE}/Runtime/Tests/Inner.cs", lines=900)
        self.write_cs(f"{CORE}/Samples~/Demo/BigSample.cs", lines=900)
        self.write_cs("FacialControl/Packages/com.example.other/Runtime/Big.cs", lines=900)
        self.write_cs("FacialControl/Assets/Big.cs", lines=900)
        self.assertTrue(cs.check_sizes(self.root, self.oversize).ok)

    def test_CheckSizes_MalformedListLine_Fails(self) -> None:
        self.oversize.parent.mkdir(parents=True, exist_ok=True)
        self.oversize.write_text("no-number-here\n", encoding="utf-8")
        self.assertFalse(cs.check_sizes(self.root, self.oversize).ok)

    def test_CheckSizes_BackslashPathInList_MatchesSameFile(self) -> None:
        rel = f"{CORE}/Runtime/Win.cs"
        self.write_cs(rel, lines=600)
        self.oversize.parent.mkdir(parents=True, exist_ok=True)
        self.oversize.write_text(rel.replace("/", "\\") + " 600\n", encoding="utf-8")
        self.assertTrue(cs.check_sizes(self.root, self.oversize).ok)


class UpdateTests(_RepoFixture):
    def test_Update_FileGrew_DoesNotRaiseAllowedLines(self) -> None:
        rel = f"{CORE}/Runtime/Grew.cs"
        self.write_cs(rel, lines=900)
        self.write_oversize({rel: 800})
        new, _ = cs.update_oversize_list(self.root, self.oversize)
        self.assertEqual(new[rel], 800)
        self.assertEqual(cs.load_oversize_list(self.oversize)[0][rel], 800)
        self.assertFalse(cs.check_sizes(self.root, self.oversize).ok)

    def test_Update_FileShrank_LowersAllowedLines(self) -> None:
        rel = f"{CORE}/Runtime/Shrank.cs"
        self.write_cs(rel, lines=650)
        self.write_oversize({rel: 800})
        cs.update_oversize_list(self.root, self.oversize)
        self.assertEqual(cs.load_oversize_list(self.oversize)[0], {rel: 650})

    def test_Update_FileAtOrBelowLimit_RemovesEntry(self) -> None:
        rel = f"{CORE}/Runtime/Small.cs"
        self.write_cs(rel, lines=500)
        self.write_oversize({rel: 800})
        cs.update_oversize_list(self.root, self.oversize)
        self.assertEqual(cs.load_oversize_list(self.oversize)[0], {})

    def test_Update_MissingFile_RemovesEntry(self) -> None:
        self.write_oversize({f"{CORE}/Runtime/Gone.cs": 800})
        cs.update_oversize_list(self.root, self.oversize)
        self.assertEqual(cs.load_oversize_list(self.oversize)[0], {})

    def test_Update_WithoutAcceptNew_DoesNotAddNewOversizeFile(self) -> None:
        rel = f"{CORE}/Runtime/New.cs"
        self.write_cs(rel, lines=600)
        self.assertEqual(self.run_main("--update"), 1)
        self.assertEqual(cs.load_oversize_list(self.oversize)[0], {})

    def test_Update_WithAcceptNew_AddsNewOversizeFileButKeepsExistingLimit(self) -> None:
        new_rel = f"{CORE}/Runtime/New.cs"
        old_rel = f"{CORE}/Runtime/Old.cs"
        self.write_cs(new_rel, lines=600)
        self.write_cs(old_rel, lines=900)
        self.write_oversize({old_rel: 800})
        cs.update_oversize_list(self.root, self.oversize, accept_new=True)
        self.assertEqual(cs.load_oversize_list(self.oversize)[0], {new_rel: 600, old_rel: 800})

    def test_Update_OutputIsSortedWithForwardSlashes(self) -> None:
        a = f"{OSC}/Runtime/A.cs"
        b = f"{CORE}/Editor/B.cs"
        self.write_cs(a, lines=600)
        self.write_cs(b, lines=700)
        cs.update_oversize_list(self.root, self.oversize, accept_new=True)
        body = [l for l in self.oversize.read_text(encoding="utf-8").splitlines() if not l.startswith("#")]
        self.assertEqual(body, sorted(body))
        self.assertTrue(all("\\" not in l for l in body))
        self.assertNotIn(b"\r\n", self.oversize.read_bytes())

    def test_Main_AcceptNewWithoutUpdate_IsRejected(self) -> None:
        with redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
            cs.main(["--root", str(self.root), "--accept-new"])


class RemovedTypeTests(_RepoFixture):
    def set_removed(self, *names: str) -> None:
        self.removed.write_text("# 消した型\n" + "".join(n + "\n" for n in names), encoding="utf-8")

    def test_CheckRemovedTypes_EmptyList_Passes(self) -> None:
        self.write_cs(f"{CORE}/Runtime/A.cs", text="public class Anything {}\n")
        self.assertTrue(cs.check_removed_types(self.root, self.removed).ok)

    def test_CheckRemovedTypes_DeclaredAnyKind_Fails(self) -> None:
        self.set_removed("GoneClass", "GoneStruct", "IGone", "GoneEnum")
        self.write_cs(
            f"{OSC}/Tests/EditMode/X.cs",
            text=(
                "namespace N {\n"
                "    internal sealed class GoneClass<T> : Base where T : class {}\n"
                "    public readonly struct GoneStruct {}\n"
                "    public interface IGone {}\n"
                "    enum GoneEnum : byte { A }\n"
                "}\n"
            ),
        )
        result = cs.check_removed_types(self.root, self.removed)
        self.assertEqual(len(result.errors), 4, result.errors)
        self.assertIn(":2:", result.errors[0])

    def test_CheckRemovedTypes_AnywhereUnderPackages_Fails(self) -> None:
        self.set_removed("Gone")
        self.write_cs("FacialControl/Packages/com.example.other/Samples~/S.cs", text="class Gone {}\n")
        self.assertFalse(cs.check_removed_types(self.root, self.removed).ok)

    def test_CheckRemovedTypes_OutsidePackages_Ignored(self) -> None:
        self.set_removed("Gone")
        self.write_cs("FacialControl/Assets/S.cs", text="class Gone {}\n")
        self.write_cs("dotnet/S.cs", text="class Gone {}\n")
        self.assertTrue(cs.check_removed_types(self.root, self.removed).ok)

    def test_CheckRemovedTypes_InCommentsAndStrings_Ignored(self) -> None:
        self.set_removed("Gone")
        self.write_cs(
            f"{CORE}/Runtime/A.cs",
            text=(
                "// class Gone {}\n"
                "/* struct Gone\n   interface Gone */\n"
                "/// <summary>enum Gone</summary>\n"
                'var a = "class Gone";\n'
                'var b = @"x ""class Gone"" y";\n'
                'var c = $"{x} class Gone";\n'
                "var d = '\"'; var e = \"\\\"class Gone\";\n"
                "class Kept {}\n"
            ),
        )
        result = cs.check_removed_types(self.root, self.removed)
        self.assertTrue(result.ok, result.errors)

    def test_FindTypeDeclarations_QuotedCommentMarkerInInterpolationHole_StillFindsLaterDeclaration(self) -> None:
        src = 'var s = $"{(a ? "/*" : "b")}";\nclass Gone {}\n/* */\n'
        self.assertEqual(cs.find_type_declarations(src, ["Gone"]), [(2, "class", "Gone")])

    def test_FindTypeDeclarations_QuoteInVerbatimInterpolationHole_DoesNotLeakStringText(self) -> None:
        src = '$@"{d["k"]}\n text class Gone text\n";\n'
        self.assertEqual(cs.find_type_declarations(src, ["Gone"]), [])

    def test_FindTypeDeclarations_NestedInterpolationAndEscapedBraces_EndStringCorrectly(self) -> None:
        src = (
            'var s = $"{{class Gone}} {F($"{x["y"]}", new[] { "}" })} class Gone";\n'
            'var t = @$"{{ {d["z"]} ""q"" }}";\n'
            "class Gone {}\n"
        )
        self.assertEqual(cs.find_type_declarations(src, ["Gone"]), [(3, "class", "Gone")])

    def test_FindTypeDeclarations_CharLiteralsWithQuotesAndBraces_AreSkipped(self) -> None:
        src = "var a = $\"{'\"'}{'}'}\"; var b = '\\'';\nstruct Gone {}\n"
        self.assertEqual(cs.find_type_declarations(src, ["Gone"]), [(2, "struct", "Gone")])

    def test_FindTypeDeclarations_VerbatimIdentifier_IsSameName(self) -> None:
        src = "public class @Gone {}\nenum @GoneEnum { A }\nclass @GoneLonger {}\n"
        self.assertEqual(
            cs.find_type_declarations(src, ["Gone", "GoneEnum"]),
            [(1, "class", "Gone"), (2, "enum", "GoneEnum")],
        )

    def test_CheckRemovedTypes_UsageWithoutDeclaration_Ignored(self) -> None:
        self.set_removed("Gone")
        self.write_cs(
            f"{CORE}/Runtime/A.cs",
            text="class Other { Gone _g; GoneExtra _x; void F() { new Gone(); } }\nclass GoneLonger {}\n",
        )
        self.assertTrue(cs.check_removed_types(self.root, self.removed).ok)

    def test_CheckRemovedTypes_DeclarationAfterBlockCommentOnSameLine_Fails(self) -> None:
        self.set_removed("Gone")
        self.write_cs(f"{CORE}/Runtime/A.cs", text="/* note */ public class Gone {}\n")
        self.assertFalse(cs.check_removed_types(self.root, self.removed).ok)

    def test_CheckRemovedTypes_InvalidName_Fails(self) -> None:
        self.set_removed("Not A Name")
        self.assertFalse(cs.check_removed_types(self.root, self.removed).ok)


class MainTests(_RepoFixture):
    def test_Main_CleanTree_ReturnsZero(self) -> None:
        self.write_cs(f"{CORE}/Runtime/A.cs", lines=10)
        self.assertEqual(self.run_main(), 0)
        self.assertIn("成功", self.stdout)

    def test_Main_Violation_ReturnsOne(self) -> None:
        self.write_cs(f"{CORE}/Runtime/A.cs", lines=501)
        self.assertEqual(self.run_main(), 1)
        self.assertIn("A.cs", self.stderr)


class RepositoryStateTests(unittest.TestCase):
    """リポジトリの現在の状態で検査が成功すること(完了の条件)。"""

    def test_Main_CurrentRepository_Passes(self) -> None:
        out, err = io.StringIO(), io.StringIO()
        with redirect_stdout(out), redirect_stderr(err):
            code = cs.main([])
        self.assertEqual(code, 0, err.getvalue())


if __name__ == "__main__":
    unittest.main()
