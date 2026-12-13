using System.Collections.Generic;
using Kesa.Engine.Runtime;
using Kesa.Engine.Script;
using Kesa.Engine.Tests.Loading;
using NUnit.Framework;

namespace Kesa.Engine.Tests.Runtime
{
    /// <summary><c>==</c>는 런타임 값을 가리키는 대상이나 내용으로 비교한다 (spec-gaps G142).</summary>
    public class WorldEqualityTests : LoaderTestBase
    {
        private const string Schema =
            "component(\"Health\", current=field(int, default=5))\n" +
            "component(\"Wounded\", turns=field(int, default=0), depth=field(int, default=0))\n" +
            "component(\"Skill\", key=\"SkillDef\", keys=\"all\", level=field(int, default=0))\n" +
            "component(\"Out\", bits=field(str, default=\"\"))\n" +
            "deftype(\"SkillDef\")\n" +
            "deftype(\"Unit\", cost=const(int, default=1), components=[\"Health\", \"Skill\", \"Out\"])\n";

        [TestCase("u.Health == u.Health", true)]
        [TestCase("u.Health == v.Health", false)]
        [TestCase("u.Skill == u.Skill", true)]
        [TestCase("u.Skill == v.Skill", false)]
        [TestCase("u.Skill.Cooking == u.Skill[\"Cooking\"]", true)]
        [TestCase("u.Skill.Cooking == u.Skill.Mining", false)]
        [TestCase("u.Skill.Cooking == u.Health", false)]
        [TestCase("u.Unit == u.Unit", true)]
        [TestCase("u.Unit == v.Unit", false)]
        [TestCase("range(3) == range(3)", true)]
        [TestCase("range(0) == range(5, 5)", true)]
        [TestCase("range(1, 2) == range(1, 8, 7)", true)]
        [TestCase("range(3) == range(0, 6, 2)", false)]
        [TestCase("range(3) == [0, 1, 2]", false)]
        [TestCase("{i: i * 2 for i in range(20)}[7.0] == 14", true)]
        [TestCase("[k for k in {i % 10: i for i in range(30)}] == [0, 1, 2, 3, 4, 5, 6, 7, 8, 9]", true)]
        [TestCase("{i % 10: i for i in range(30)}[3] == 23", true)]
        [TestCase("{\"a\": 1, \"b\": 2, \"c\": 3, \"d\": 4, \"e\": 5, \"f\": 6, \"g\": 7, \"h\": 8, \"i\": 9}[\"h\"] == 8", true)]
        [TestCase("({i: 0 for i in range(10)} | {i: 1 for i in range(5, 15)})[7] == 1", true)]
        [TestCase("[k for k in {i: 0 for i in range(10)} | {i: 1 for i in range(5, 15)}] == [i for i in range(15)]", true)]
        [TestCase("9 in {i: i for i in range(10)}", true)]
        [TestCase("12 in {i: i for i in range(10)}", false)]
        [TestCase("9.5 in {i: i for i in range(10)}", false)]
        [TestCase("{i: i for i in range(10)} == {9 - i: 9 - i for i in range(10)}", true)]
        [TestCase("{i: i for i in range(10)} == {i: i for i in range(1, 11)}", false)]
        [TestCase("2.0 in range(5)", true)]
        [TestCase("2.5 in range(5)", false)]
        [TestCase("max(range(-9000000000000000000, 9000000000000000000, 5000000000000000000)) == 6000000000000000000", true)]
        [TestCase("[x for x in range(9000000000000000000, -9000000000000000000, -5000000000000000000)][3] == -6000000000000000000", true)]
        [TestCase("Wounded(turns=3, depth=1) == Wounded(depth=1, turns=3)", true)]
        [TestCase("Wounded(turns=3) == Wounded(turns=4)", false)]
        [TestCase("Wounded(turns=3) == Wounded(turns=3, depth=0)", false)]
        [TestCase("u.Health in [v.Health, u.Health]", true)]
        [TestCase("text(\"a\", n=1, m=u) == text(\"a\", m=u, n=1)", true)]
        [TestCase("text(\"a\", n=1) == text(\"a\", n=2)", false)]
        [TestCase("text(\"a\") == text(\"b\")", false)]
        public void RuntimeValuesCompareByWhatTheyPointAtOrHold(string expression, bool equal)
        {
            Mod("banking", schema: Schema,
                defs: "SkillDef(\"Cooking\")\nSkillDef(\"Mining\")\nUnit(\"Scout\")\n" +
                      "@command(free=True, acts_for=None)\n" +
                      "def Probe(u: Ref[Unit], v: Ref[Unit]):\n" +
                      "    u.Out.bits = \"yes\" if " + expression + " else \"no\"\n");
            var world = new World(LoadClean());
            var u = world.Create("banking:Scout");
            var v = world.Create("banking:Scout");
            var result = world.Submit("host", "banking.Probe",
                new Dictionary<string, Value> { ["u"] = new EntityValue(u), ["v"] = new EntityValue(v) });
            Assert.That(result.Succeeded, Is.True, result.Error?.ToString());
            Assert.That(((StrValue)world.Get(u, world.Member("Out", "bits"))).Value, Is.EqualTo(equal ? "yes" : "no"));
        }
    }
}
