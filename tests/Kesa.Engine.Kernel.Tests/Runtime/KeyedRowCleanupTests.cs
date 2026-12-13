using System.Linq;
using Kesa.Engine.Runtime;
using Kesa.Engine.Script;
using Kesa.Engine.Tests.Loading;
using NUnit.Framework;

namespace Kesa.Engine.Tests.Runtime
{
    /// <summary>엔티티 키 줄이 사라질 때 그 줄에 딸린 것도 함께 사라져 저장이 다시 읽힌다.</summary>
    public class KeyedRowCleanupTests : LoaderTestBase
    {
        private const string Schema =
            "def op_val(o):\n    t = 0\n    for r in contribs(o, \"val\"):\n        t = t + r.value\n    return floor(t)\n" +
            "component(\"Mark\", n=field(int, default=0))\n" +
            "component(\"Opinion\", key=Ref[\"Target\"], base=field(int, default=0), val=derived(int, op_val))\n" +
            "component(\"Rivalry\", key=Ref[\"Target\"], heat=field(int, default=lambda r: 1 / 2))\n" +
            "deftype(\"Target\", components=[\"Mark\"])\n" +
            "deftype(\"Person\", components=[\"Opinion\", \"Rivalry\"])\n";

        private const string Defs = "Person(\"Alice\")\nTarget(\"Bob\")\n";

        private static string Problems(WorldLoadResult r) => string.Join("\n", r.Diagnostics.Select(d => d.ToString()));

        [Test]
        public void DestroyingTheKeyDropsTheContributionsOnItsRow()
        {
            Mod("banking", schema: Schema, defs: Defs);
            var loaded = LoadClean();
            var w = new World(loaded);
            var a = w.Create("banking:Alice");
            var b = w.Create("banking:Bob");
            w.AddRow(a, "Opinion", b);
            w.AddContribution(a, w.Member("Opinion", "val"), b, "add", new IntValue(3));
            w.Destroy(b);
            var r = World.Load(loaded, w.Save());
            Assert.That(r.World, Is.Not.Null, Problems(r));
        }

        [Test]
        public void AFailedRowKeepsTheKeyIndexOfAnotherRowWithTheSameKey()
        {
            Mod("banking", schema: Schema, defs: Defs);
            var loaded = LoadClean();
            var w = new World(loaded);
            var a = w.Create("banking:Alice");
            var b = w.Create("banking:Bob");
            w.AddRow(a, "Opinion", b);
            Assert.Catch(() => w.AddRow(a, "Rivalry", b));
            w.Destroy(b);
            Assert.That(w.RowEntities(a, "Opinion"), Is.Empty, "the row keyed by the destroyed entity goes with it");
            var r = World.Load(loaded, w.Save());
            Assert.That(r.World, Is.Not.Null, Problems(r));
        }
    }
}
