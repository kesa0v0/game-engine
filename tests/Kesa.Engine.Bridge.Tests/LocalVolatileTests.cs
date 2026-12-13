using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Kesa.Engine.Bridge.Local;
using Kesa.Engine.Diagnostics;
using Kesa.Engine.Loading;
using Kesa.Engine.Runtime;
using NUnit.Framework;

namespace Kesa.Engine.Bridge.Tests
{
    /// <summary>보기 규칙이 걸린 컴포넌트는 보는 쪽이 바뀌면 달리 보이므로 그 엔티티의 도장을 믿지 않게 한다 (G251).</summary>
    public class LocalVolatileTests
    {
        [Test]
        public async Task AnEntityWithARuledComponentIsReadAgainEveryTime()
        {
            string root = Path.Combine(Path.GetTempPath(), "kesa-volatile-" + Environment.ProcessId);
            if (Directory.Exists(root)) Directory.Delete(root, true);
            void Write(string path, string text)
            {
                var full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, text, new UTF8Encoding(false));
            }
            Write("arena/mod.py", "Mod(id=\"arena\")\nuse_all(\"schema/\")\nuse_all(\"defs/\")\n");
            Write("arena/schema/types.py",
                "component(\"Spy\", on=field(bool, default=False))\ncomponent(\"Secret\", v=field(int, default=42))\n" +
                "deftype(\"Hero\", components=[\"Spy\", \"Seatable\"])\ndeftype(\"Box\", components=[\"Secret\"])\n");
            Write("arena/defs/defs.py",
                "Hero(\"Red\")\nBox(\"Chest\")\n" +
                "@view_rule(Secret)\ndef spied(viewer, entity):\n    return viewer is not None and viewer.Spy.on\n" +
                "@command(free=True, acts_for=None)\ndef Toggle():\n    for h in query(Hero):\n        h.Spy.on = not h.Spy.on\n");
            var bag = new DiagnosticBag();
            var content = ContentLoader.Load(root, ModSorter.Sort(ModDiscovery.Discover(root, bag), bag), bag);
            Assert.That(bag.ToSortedList(), Is.Empty, string.Join("\n", bag.ToSortedList()));
            var world = new World(content);
            var red = world.Create("arena:Red");
            var chest = world.Create("arena:Chest");
            world.Seat(red, "alice");
            var host = new LocalHost(content, world);
            var alice = await host.Open("alice");

            var listed = (await alice.Entities()).ToDictionary(e => e.Entity.Id);
            Assert.That(listed[chest.Value].Volatile, Is.True);
            Assert.That(listed[red.Value].Volatile, Is.False);
            long before = listed[chest.Value].Version;
            Assert.That((await alice.Read(chest.Value))!.Select(c => c.Name), Is.Empty);

            Assert.That((await alice.Submit("arena.Toggle", new System.Collections.Generic.Dictionary<string, BridgeValue>())).Succeeded, Is.True);
            Assert.That((await alice.Entities()).Single(e => e.Entity.Id == chest.Value).Version, Is.EqualTo(before), "the stamp alone would miss it");
            Assert.That((await alice.Read(chest.Value))!.Select(c => c.Name), Is.EqualTo(new[] { "Secret" }));
        }
    }
}
