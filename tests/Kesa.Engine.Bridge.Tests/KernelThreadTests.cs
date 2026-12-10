using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Kesa.Engine.Bridge.Local;
using Kesa.Engine.Diagnostics;
using Kesa.Engine.Loading;
using Kesa.Engine.Runtime;
using NUnit.Framework;

namespace Kesa.Engine.Bridge.Tests
{
    /// <summary>
    /// 커널 작업 스레드 (G494~G498): 무거운 호출은 전용 스레드로 가고, 읽기는 쉴 때 그 자리에서 돌며, 한 번에 한 스레드만 안쪽에 들어가고
    /// 낸 순서를 지킨다.
    /// </summary>
    public class KernelThreadTests
    {
        private static readonly IReadOnlyDictionary<string, BridgeValue> NoArgs = new Dictionary<string, BridgeValue>();
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

        private FakeOperator _inner = null!;
        private KernelThread _kernel = null!;
        private IHostSession _session = null!;

        [SetUp]
        public async Task Open()
        {
            _inner = new FakeOperator();
            _kernel = new KernelThread(_inner);
            _session = await _kernel.Open("alice");
        }

        [TearDown]
        public void Close()
        {
            _inner.Gate.Set();
            _kernel.Dispose();
        }

        private void WaitUntilRunning()
        {
            Assert.That(SpinWait.SpinUntil(() => _kernel.Running != null, Limit), "the kernel thread never started the call");
        }

        [Test]
        public async Task AHeavyCallRunsOnTheKernelThreadWithoutHoldingTheCaller()
        {
            _inner.Gate.Reset();
            var delivered = _session.Deliver("Slow", NoArgs);
            Assert.That(delivered.IsCompleted, Is.False);
            WaitUntilRunning();
            Assert.That(_kernel.Running, Is.EqualTo("Deliver Slow"));

            _inner.Gate.Set();
            await delivered.AsTask().WaitAsync(Limit);
            Assert.That(_kernel.Running, Is.Null);
            Assert.That(_inner.Session.Threads["Deliver"], Is.Not.EqualTo(Environment.CurrentManagedThreadId));
        }

        [Test]
        public void AReadWhileIdleRunsInPlace()
        {
            var version = _session.Version();
            Assert.That(version.IsCompleted, Is.True);
            Assert.That(_inner.Session.Threads["Version"], Is.EqualTo(Environment.CurrentManagedThreadId));
        }

        [Test]
        public async Task AReadWhileBusyWaitsBehindTheHeavyCall()
        {
            _inner.Gate.Reset();
            var delivered = _session.Deliver("Slow", NoArgs);
            WaitUntilRunning();
            var version = _session.Version();
            Assert.That(version.IsCompleted, Is.False);
            Assert.That(_kernel.Queued, Is.EqualTo(1));

            _inner.Gate.Set();
            await delivered.AsTask().WaitAsync(Limit);
            await version.AsTask().WaitAsync(Limit);
            Assert.That(_inner.Session.Order, Is.EqualTo(new[] { "Deliver", "Version" }));
        }

        [Test]
        public void AnErrorReachesTheCaller()
        {
            Assert.ThrowsAsync<InvalidOperationException>(async () => await _session.Deliver("Throw", NoArgs).AsTask().WaitAsync(Limit));
            Assert.That(_session.Version().IsCompleted, Is.True, "the kernel thread is free again");
        }

        [Test]
        public async Task TheCallerDoesNotContinueOnTheKernelThread()
        {
            await _session.Deliver("Slow", NoArgs).AsTask().WaitAsync(Limit);
            Assert.That(Environment.CurrentManagedThreadId, Is.Not.EqualTo(_inner.Session.Threads["Deliver"]));
        }

        [Test]
        public async Task ABotIsHandedTheInnerSessionSoItCanReadWithoutWaitingForItself()
        {
            var bot = await _session.Bot("waiter", 1).AsTask().WaitAsync(Limit);
            bool acted = await bot.Act(_session).AsTask().WaitAsync(Limit);
            Assert.That(acted, Is.True);
            Assert.That(_inner.Session.BotSaw, Is.SameAs(_inner.Session));
        }

        [Test]
        public async Task NeverTwoThreadsInsideAtOnce()
        {
            var callers = Enumerable.Range(0, 4).Select(c => Task.Run(async () =>
            {
                for (int i = 0; i < 200; i++)
                {
                    if ((i + c) % 3 == 0) await _session.Deliver("Quick", NoArgs);
                    else await _session.Version();
                }
            }));
            await Task.WhenAll(callers).WaitAsync(Limit);
            Assert.That(_inner.Session.MostInside, Is.EqualTo(1));
            Assert.That(_inner.Session.Order.Count, Is.EqualTo(800));
        }

        [Test]
        public void AClosedKernelThreadRefusesNewCalls()
        {
            _kernel.Dispose();
            Assert.Throws<ObjectDisposedException>(() => _session.Version());
        }

        // ---- 가짜 안쪽 ----

        private sealed class FakeOperator : IHostOperator
        {
            public readonly ManualResetEventSlim Gate = new ManualResetEventSlim(true);
            public FakeSession Session = null!;

            public ValueTask<IHostSession> Open(string connection) => new ValueTask<IHostSession>(Session = new FakeSession(Gate));
            public ValueTask<BridgeContent> Content() => throw new NotSupportedException();
            public ValueTask<IReadOnlyList<BridgeSeat>> SeatChoices() => throw new NotSupportedException();
            public ValueTask Seat(long entity, string connection, bool ai = false) => throw new NotSupportedException();
            public ValueTask Unseat(long entity) => throw new NotSupportedException();
            public ValueTask<BridgeAdvance> Advance(int ticks) => throw new NotSupportedException();
            public ValueTask<BridgeProblems> Problems(long since) => throw new NotSupportedException();
            public ValueTask<byte[]> Save() => throw new NotSupportedException();
            public ValueTask<BridgeLoad> Load(byte[] save) => throw new NotSupportedException();
        }

        private sealed class FakeSession : IHostSession
        {
            private readonly ManualResetEventSlim _gate;
            private int _inside;

            public FakeSession(ManualResetEventSlim gate) => _gate = gate;

            public readonly ConcurrentDictionary<string, int> Threads = new ConcurrentDictionary<string, int>();
            public readonly List<string> Order = new List<string>();
            public int MostInside;
            public IHostSession? BotSaw;

            private T Enter<T>(string name, Func<T> body)
            {
                int now = Interlocked.Increment(ref _inside);
                if (now > MostInside) MostInside = now;
                try
                {
                    Threads[name] = Environment.CurrentManagedThreadId;
                    Order.Add(name);
                    return body();
                }
                finally
                {
                    Interlocked.Decrement(ref _inside);
                }
            }

            public string Connection => "alice";
            public ValueTask<long> Version() => new ValueTask<long>(Enter("Version", () => 7L));

            public ValueTask<BridgeResult> Deliver(string command, IReadOnlyDictionary<string, BridgeValue> arguments) =>
                new ValueTask<BridgeResult>(Enter<BridgeResult>("Deliver", () =>
                {
                    if (command == "Throw") throw new InvalidOperationException("the command failed");
                    if (command == "Slow") _gate.Wait();
                    return null!;
                }));

            public ValueTask<IScriptBot> Bot(string bot, long entity, IReadOnlyDictionary<string, BridgeValue>? settings = null, long? seed = null,
                int? stepBudget = null) => new ValueTask<IScriptBot>(new FakeBot(this));

            private sealed class FakeBot : IScriptBot
            {
                private readonly FakeSession _owner;
                public FakeBot(FakeSession owner) => _owner = owner;
                public string Bot => "waiter";
                public long Entity => 1;
                public IReadOnlyList<BridgeReason> LastProblems => Array.Empty<BridgeReason>();

                public async ValueTask<bool> Act(IHostSession me)
                {
                    _owner.BotSaw = me;
                    await me.Version();
                    return true;
                }

                public ValueTask<byte[]> Save() => throw new NotSupportedException();
            }

            public ValueTask<IReadOnlyList<BridgeEntity>> Seats() => throw new NotSupportedException();
            public ValueTask<long> Tick() => throw new NotSupportedException();
            public ValueTask<IReadOnlyList<BridgeCommand>> Commands() => throw new NotSupportedException();
            public ValueTask<IReadOnlyList<BridgeCommand>> UiActions() => throw new NotSupportedException();
            public ValueTask<string?> CheckCall(string function, int argumentCount) => throw new NotSupportedException();
            public ValueTask<BridgeCall> Call(string key, string function, IReadOnlyList<BridgeValue> arguments) => throw new NotSupportedException();
            public ValueTask<IReadOnlyList<string>> Changed() => throw new NotSupportedException();
            public ValueTask Unbind(string key) => throw new NotSupportedException();
            public ValueTask<BridgeWorldObjects> WorldObjects(long since) => throw new NotSupportedException();
            public ValueTask<BridgeWorldObject?> WorldObject(string key, long entity) => throw new NotSupportedException();
            public ValueTask<BridgeWorldMarks> WorldMarks(long since) => throw new NotSupportedException();
            public ValueTask<BridgeWorldFx> WorldFx(long since) => throw new NotSupportedException();
            public ValueTask<BridgeResult?> WorldInput(string input, IReadOnlyList<long> entities, BridgeWhere? place = null) => throw new NotSupportedException();
            public ValueTask Cursor(string space, BridgeValue? place) => throw new NotSupportedException();
            public ValueTask Drag(string input, BridgeValue? value) => throw new NotSupportedException();
            public ValueTask<IReadOnlyList<BridgeWorldInput>> WorldInputs() => throw new NotSupportedException();
            public ValueTask<IReadOnlyList<BridgeListed>> Entities() => throw new NotSupportedException();
            public ValueTask<IReadOnlyList<BridgeComponent>?> Read(long entity) => throw new NotSupportedException();
            public ValueTask<IReadOnlyList<BridgeRequest>> OpenRequests() => throw new NotSupportedException();
            public ValueTask<IReadOnlyList<BridgeRequest>> UndrawnRequests() => throw new NotSupportedException();
            public ValueTask<BridgeMoves> LegalResponses(long request, int max) => throw new NotSupportedException();
            public ValueTask<BridgeMoves> LegalMoves(string command, IReadOnlyDictionary<string, BridgeValue> given, int max) => throw new NotSupportedException();
            public ValueTask<BridgeMoves> LegalUiMoves(string action, IReadOnlyDictionary<string, BridgeValue> given, int max) => throw new NotSupportedException();
            public ValueTask<BridgeResult> Check(string name, IReadOnlyDictionary<string, BridgeValue> arguments) => throw new NotSupportedException();
            public ValueTask<long> UiVersion() => throw new NotSupportedException();
            public ValueTask<BridgeResult> Submit(string command, IReadOnlyDictionary<string, BridgeValue> arguments) => throw new NotSupportedException();
            public ValueTask<BridgeResult> Respond(long request, string command, IReadOnlyDictionary<string, BridgeValue> arguments) => throw new NotSupportedException();
            public ValueTask<BridgeResult> Act(string action, IReadOnlyDictionary<string, BridgeValue> arguments) => throw new NotSupportedException();
            public ValueTask<IReadOnlyList<BridgeBot>> Bots() => throw new NotSupportedException();
            public ValueTask<IScriptBot> LoadBot(byte[] saved, int? stepBudget = null) => throw new NotSupportedException();
        }
    }

    /// <summary>진짜 커널을 감싸도 커맨드·읽기·봇이 그대로 돈다 (G494).</summary>
    public class KernelThreadLocalTests
    {
        private const string Schema =
            "component(\"Hp\", v=field(int, default=3))\n" +
            "deftype(\"Hero\", components=[\"Hp\", \"Seatable\"])\n" +
            "deftype(\"Unit\", components=[\"Hp\"])\n";

        private const string Defs =
            "Hero(\"Red\")\nUnit(\"Soldier\")\n" +
            "@command(free=True, acts_for=None)\ndef Grind(target: Ref[Unit]):\n" +
            "    t = 0\n    for i in range(20000):\n        t = t + i % 7\n    target.Hp.v += 1\n" +
            "@bot\ndef poker(me: Ref[Hero]):\n    submit(\"Grind\", target=[u for u in query(Unit)][0])\n" +
            "def hp(u):\n    return u.Hp.v\n";

        private string _root = "";

        [TearDown]
        public void Close()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        [Test]
        public async Task CommandsReadsAndBotsGoThroughTheKernelThread()
        {
            _root = Path.Combine(Path.GetTempPath(), "kesa-engine-tests", Environment.ProcessId + "-" + TestContext.CurrentContext.Test.ID);
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
            Directory.CreateDirectory(Path.Combine(_root, "grind", "defs"));
            Directory.CreateDirectory(Path.Combine(_root, "grind", "schema"));
            File.WriteAllText(Path.Combine(_root, "grind", "mod.py"), "Mod(id=\"grind\")\nuse_all(\"schema/\")\nuse_all(\"defs/\")\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(_root, "grind", "schema", "types.py"), Schema, new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(_root, "grind", "defs", "defs.py"), Defs, new UTF8Encoding(false));
            var bag = new DiagnosticBag();
            var content = ContentLoader.Load(_root, ModSorter.Sort(ModDiscovery.Discover(_root, bag), bag), bag);
            Assert.That(bag.ToSortedList(), Is.Empty, string.Join("\n", bag.ToSortedList()));
            var world = new World(content);
            long red = world.Create("grind:Red").Value;
            long unit = world.Create("grind:Soldier").Value;

            using var kernel = new KernelThread(new LocalHost(content, world));
            await kernel.Seat(red, "alice").AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            var alice = await kernel.Open("alice");

            var target = new Dictionary<string, BridgeValue> { ["target"] = new BridgeEntity(unit, null) };
            var delivered = await alice.Submit("grind.Grind", target).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.That(delivered.Succeeded, Is.True, string.Join("; ", delivered.Reasons.Select(r => r.Message ?? r.Kind.ToString())));

            var bot = await alice.Bot("grind.poker", red).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.That(await bot.Act(alice).AsTask().WaitAsync(TimeSpan.FromSeconds(10)), Is.True);

            var hp = await alice.Call("hp", "grind.hp", new[] { new BridgeEntity(unit, null) });
            Assert.That(hp.Error, Is.Null);
            Assert.That(((BridgeInt)hp.Value!).Value, Is.EqualTo(5));
        }
    }
}
