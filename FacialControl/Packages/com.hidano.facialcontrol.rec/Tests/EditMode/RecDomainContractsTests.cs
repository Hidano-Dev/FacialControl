using Hidano.FacialControl.Rec.Domain.Interfaces;
using NUnit.Framework;

using Hidano.FacialControl.Testing;
namespace Hidano.FacialControl.Rec.Tests.EditMode
{
    [TestFixture]
    [SmallTest]
    public class RecDomainContractsTests : SizedTestFixture
    {
        [Test]
        public void Interfaces_ExposeExpectedContracts()
        {
            Assert.That(typeof(IRecClock).GetProperty(nameof(IRecClock.ElapsedSeconds)), Is.Not.Null);
            Assert.That(typeof(IRecClock).GetMethod(nameof(IRecClock.Reset)), Is.Not.Null);
            Assert.That(typeof(IRecRecordSink).GetMethod(nameof(IRecRecordSink.Open)), Is.Not.Null);
            Assert.That(typeof(IRecRecordSink).GetMethod(nameof(IRecRecordSink.AppendRecords)), Is.Not.Null);
            Assert.That(typeof(IRecRecordSink).GetMethod(nameof(IRecRecordSink.Complete)), Is.Not.Null);
        }
    }
}
