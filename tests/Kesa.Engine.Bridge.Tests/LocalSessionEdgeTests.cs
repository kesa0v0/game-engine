using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Kesa.Engine.Bridge;
using Kesa.Engine.Bridge.Local;
using Kesa.Engine.Diagnostics;
using Kesa.Engine.Loading;
using Kesa.Engine.Runtime;
using NUnit.Framework;

namespace Kesa.Engine.Bridge.Tests
{
    /// <summary>세션의 가장자리: 판을 갈아 끼운 뒤의 효과, 넘길 수 없는 인자, 처음 묻는 표시.</summary>
    public class LocalSessionEdgeTests
    {
        private const string Schema =
            "component(\"Pos\", x=field(int, default=0))\n" +
            "deftype(\"Unit\", components=[\"Pos\"])\n" +
            "signal(\"Hit\", target=Ref[\"Unit\"], amount=int)\n";

        private const string Defs =
            "Unit(\"Foot\")\n" +
            "@command(free=True, acts_for=None)\ndef Strike(target: Ref[Unit], amount: int, times: int):\n" +
            "    for i in range(times):\n        emit(Hit(target=target, amount=amount))\n    target.Pos.x += 1\n" +
            "@world_fx(Hit)\ndef flash(target):\n    return [fx(\"flash\", at=at(0))]\n" +
            "def px(u):\n    return u.Pos.x\n" +
            "@world_marks\ndef spots():\n    return [mark(\"spot\", at=at(\"hex\", u.Pos.x)) for u in query(Unit)]\n";

        string _root = "";
        LocalHost _host = null!;
        EntityId _foot;

        [SetUp]
        public void Open()
        {
            _root = Path.Combine(Path.GetTempPath(), "kesa-session-edge-" + Environment.ProcessId + "-" + TestContext.CurrentContext.Test.Name);
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
            Directory.CreateDirectory(Path.Combine(_root, "arena", "defs"));
            Directory.CreateDirectory(Path.Combine(_root, "arena", "schema"));
            File.WriteAllText(Path.Combine(_root, "arena", "mod.py"), "Mod(id=\"arena\")\nuse_all(\"schema/\")\nuse_all(\"defs/\")\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(_root, "arena", "schema", "types.py"), Schema, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(_root, "arena", "defs", "defs.py"), Defs, new UTF8Encoding(false));
            var bag = new DiagnosticBag();
            var content = ContentLoader.Load(_root, ModSorter.Sort(ModDiscovery.Discover(_root, bag), bag), bag);
            Assert.That(bag.ToSortedList(), Is.Empty, string.Join("\n", bag.ToSortedList()));
            var world = new World(content);
            _foot = world.Create("arena:Foot");
            _host = new LocalHost(content, world);
        }

        Dictionary<string, BridgeValue> Strike(int times) => new Dictionary<string, BridgeValue>
        { ["target"] = new BridgeEntity(_foot.Value, null), ["amount"] = BridgeValue.Of(1), ["times"] = BridgeValue.Of(times) };

        [Test]
        public async Task EffectsAfterALoadFollowTheStampTheHostHolds()
        {
            var alice = await _host.Open("alice");
            long since = (await alice.WorldFx(0)).Stamp;
            for (int i = 0; i < 5; i++)
            {
                Assert.That((await alice.Submit("arena.Strike", Strike(3))).Succeeded, Is.True);
                since = (await alice.WorldFx(since)).Stamp;
            }
            long lastBatch = 5;
            Assert.That((await _host.Load(await _host.Save())).Succeeded, Is.True);
            Assert.That((await alice.Submit("arena.Strike", Strike(2))).Succeeded, Is.True);

            var after = await alice.WorldFx(since);
            Assert.That(after.Missed, Is.False);
            Assert.That(after.Batches.Count, Is.EqualTo(1));
            Assert.That(after.Batches[0].Effects.Count, Is.EqualTo(2));
            Assert.That(after.Batches[0].Batch, Is.GreaterThan(lastBatch), "batch numbers keep going up across the load");
            Assert.That(after.Stamp, Is.GreaterThan(since));
            Assert.That((await alice.WorldFx(after.Stamp)).Batches, Is.Empty);
        }

        [Test]
        public async Task AHostThatFellBehindBeforeALoadIsToldItMissedEffects()
        {
            var alice = await _host.Open("alice");
            long first = (await alice.WorldFx(0)).Stamp;
            Assert.That((await alice.Submit("arena.Strike", Strike(1))).Succeeded, Is.True);
            long since = (await alice.WorldFx(first)).Stamp;
            Assert.That((await _host.Load(await _host.Save())).Succeeded, Is.True);
            var after = await alice.WorldFx(first);
            Assert.That(after.Missed, Is.True);
            Assert.That(after.Stamp, Is.EqualTo(since));
        }

        [Test]
        public async Task AskingForAllMarksGivesNoGoneKeys()
        {
            var alice = await _host.Open("alice");
            long since = (await alice.WorldMarks(0)).Stamp;
            for (int i = 0; i < 3; i++)
            {
                await alice.Submit("arena.Strike", Strike(0));
                since = (await alice.WorldMarks(since)).Stamp;
            }
            var all = await alice.WorldMarks(0);
            Assert.That(all.Changed.Count, Is.EqualTo(1));
            Assert.That(all.Gone, Is.Empty);
        }

        [Test]
        public async Task AnArgumentThatCannotCrossIsAFailedCallAndItsKeyIsChanged()
        {
            var alice = await _host.Open("alice");
            Assert.That((await alice.Call("k", "arena.px", new BridgeValue[] { new BridgeEntity(_foot.Value, null) })).Error, Is.Null);
            Assert.That(await alice.Changed(), Is.Empty);
            var bad = await alice.Call("k", "arena.px", new BridgeValue[] { BridgeHidden.Instance });
            Assert.That(bad.Error, Is.Not.Null);
            Assert.That(await alice.Changed(), Does.Contain("k"));
        }

        [Test]
        public async Task AnArgumentThatCannotCrossIsRejectedNotThrown()
        {
            var alice = await _host.Open("alice");
            var args = new Dictionary<string, BridgeValue> { ["target"] = BridgeHidden.Instance, ["amount"] = BridgeValue.Of(1), ["times"] = BridgeValue.Of(1) };
            var submitted = await alice.Submit("arena.Strike", args);
            Assert.That(submitted.Succeeded, Is.False);
            Assert.That(submitted.Outcome, Is.EqualTo("ArgumentsRejected"));
            Assert.That((await alice.Check("arena.Strike", args)).Outcome, Is.EqualTo("ArgumentsRejected"));
            Assert.That((await alice.LegalMoves("arena.Strike", args, 10)).Moves, Is.Empty);
        }
    }
}
