using System;
using System.Buffers.Binary;
using System.IO;
using System.Text.RegularExpressions;
using Hidano.FacialControl.Domain.Services;
using Hidano.FacialControl.Rec.Adapters.FileSystem;
using Hidano.FacialControl.Rec.Domain.Models;
using Hidano.FacialControl.Rec.Domain.Services;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Rec.Tests.EditMode
{
    [TestFixture]
    [MediumTest]
    public class RecFileReaderTests : SizedTestFixture
    {
        private string _tempDirectory;

        [SetUp]
        public void SetUp()
        {
            _tempDirectory = Path.Combine(Path.GetTempPath(), "FacialControlRecTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDirectory);
        }

        [TearDown]
        public void TearDown()
        {
            if (!string.IsNullOrEmpty(_tempDirectory) && Directory.Exists(_tempDirectory))
            {
                Directory.Delete(_tempDirectory, true);
            }
        }

        [Test]
        public void TryReadRecording_ValidFile_ReturnsRecordingAndBytes()
        {
            byte[] expected = RecFrameTestData.BuildFile(CreateFrames(3));
            string filePath = WriteRecordingFile(expected);

            bool success = RecFileReader.TryReadRecording(filePath, out RecFrameRecording recording, out byte[] bytes);

            Assert.That(success, Is.True);
            Assert.That(recording, Is.Not.Null);
            Assert.That(recording.FrameCount, Is.EqualTo(3));
            Assert.That(recording.RecoveredFromTruncatedTail, Is.False);
            Assert.That(bytes, Is.EqualTo(expected));
        }

        [Test]
        public void TryReadRecording_FileWithoutFooter_LogsWarningAndRecovers()
        {
            string filePath = WriteRecordingFile(RecFrameTestData.BuildFile(CreateFrames(3), withFooter: false));

            LogAssert.Expect(LogType.Warning, new Regex("truncated"));

            bool success = RecFileReader.TryReadRecording(filePath, out RecFrameRecording recording);

            Assert.That(success, Is.True);
            Assert.That(recording.RecoveredFromTruncatedTail, Is.True);
        }

        [Test]
        public void TryReadRecording_MissingFile_LogsErrorAndReturnsFalse()
        {
            string filePath = Path.Combine(_tempDirectory, "missing.fcrec");

            LogAssert.Expect(LogType.Error, new Regex("REC load failed"));

            bool success = RecFileReader.TryReadRecording(filePath, out RecFrameRecording recording, out byte[] bytes);

            Assert.That(success, Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(bytes, Is.Null);
        }

        [Test]
        public void TryReadRecording_Version1File_LogsLegacyErrorAndReturnsFalse()
        {
            byte[] bytes = RecFrameTestData.BuildFile(CreateFrames(1));
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4, 2), RecFrameFormat.LegacyFormatVersion);
            string filePath = WriteRecordingFile(bytes);

            LogAssert.Expect(LogType.Error, new Regex("format version 1"));

            bool success = RecFileReader.TryReadRecording(filePath, out RecFrameRecording recording, out byte[] read);

            Assert.That(success, Is.False);
            Assert.That(recording, Is.Null);
            Assert.That(read, Is.Null);
        }

        private string WriteRecordingFile(byte[] bytes)
        {
            string filePath = Path.Combine(_tempDirectory, "test.fcrec");
            File.WriteAllBytes(filePath, bytes);
            return filePath;
        }

        private static SourceOutputFrame[] CreateFrames(int count)
        {
            var frames = new SourceOutputFrame[count];
            for (int i = 0; i < count; i++)
            {
                frames[i] = RecFrameTestData.CreateFrame();
                RecFrameTestData.Fill(frames[i], i, 1f / 60f, i + 1);
            }

            return frames;
        }
    }
}
