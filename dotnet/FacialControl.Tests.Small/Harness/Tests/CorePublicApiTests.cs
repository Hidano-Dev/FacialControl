using System;
using System.IO;
using Hidano.FacialControl.Domain.Models;
using Hidano.FacialControl.Testing;
using Hidano.FacialControl.Tests.Small.Harness.PublicApi;
using NUnit.Framework;

namespace Hidano.FacialControl.Tests.Small.HarnessTests
{
    /// <summary>
    /// Domain と Application の公開 API が、コミットされた一覧（<c>dotnet/api/core-public-api.txt</c>）と一致することを確かめる。
    /// 構造だけを変える PR で、公開 API が意図せず変わっていないことを機械で確かめるための検査。
    /// </summary>
    /// <remarks>
    /// API を意図して変えたときは、環境変数 <see cref="UpdateVariable"/> を <c>1</c> にして実行すると一覧を書き直す
    /// （<c>docs/testing.md</c>「公開 API の一覧」）。一覧のファイルを読むので Medium。
    /// </remarks>
    [MediumTest]
    public sealed class CorePublicApiTests : SizedTestFixture
    {
        public const string UpdateVariable = "FACIALCONTROL_UPDATE_PUBLIC_API";

        private const string SnapshotRelativePath = "api/core-public-api.txt";
        private const string SolutionFileName = "FacialControl.Dotnet.sln";

        /// <summary>一覧の対象。Core アセンブリに入っている Unity の代わりの型（UnityEngine.*）は対象にしない。</summary>
        private const string NamespacePrefix = "Hidano.FacialControl";

        [Test]
        public void CorePublicApi_MatchesCommittedSnapshot()
        {
            var actual = PublicApiSnapshot.Generate(typeof(FacialProfile).Assembly, NamespacePrefix);
            var path = Path.Combine(FindDotnetDirectory(), SnapshotRelativePath);

            if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, actual);
                Assert.Pass("公開 API の一覧を書き直しました: " + path);
            }

            Assert.That(File.Exists(path), Is.True,
                "公開 API の一覧がありません: " + path + "\n" + UpdateInstruction());

            var expected = PublicApiDiff.NormalizeNewlines(File.ReadAllText(path));
            var diff = PublicApiDiff.Compare(expected, actual);
            if (!diff.IsEmpty)
            {
                Assert.Fail(
                    "Domain / Application の公開 API が一覧（" + SnapshotRelativePath + "）と違います。\n" +
                    "- は一覧にあって実際には無い行、+ は実際にあって一覧に無い行です。\n\n" +
                    diff.Describe() + "\n" + UpdateInstruction());
            }

            // 行の集合が同じでも、並びや書式（生成し直さずに手で編集した等）が違えば失敗にする。
            Assert.That(expected, Is.EqualTo(actual),
                "公開 API の一覧の並びか書式が生成結果と違います。\n" + UpdateInstruction());
        }

        private static string UpdateInstruction()
        {
            return "意図した変更なら、リポジトリ直下で `" + UpdateVariable + "=1 dotnet test dotnet/` を実行して一覧を書き直し、" +
                "差分をコミットしてください（Windows の PowerShell では `$env:" + UpdateVariable + "=\"1\"; dotnet test dotnet/`）。";
        }

        /// <summary>テストの出力先から上へたどり、ソリューションのあるディレクトリ（リポジトリの dotnet/）を探す。</summary>
        private static string FindDotnetDirectory()
        {
            var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
            while (directory != null)
            {
                if (File.Exists(Path.Combine(directory.FullName, SolutionFileName)))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            throw new InvalidOperationException(
                SolutionFileName + " が見つかりません（起点: " + TestContext.CurrentContext.TestDirectory + "）。");
        }
    }
}
