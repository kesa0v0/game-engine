using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Kesa.Engine.Bridge
{
    /// <summary>
    /// 감싼 호스트를 전용 스레드 하나에서 돌린다 (G494·G495). 판을 바꾸거나 오래 걸릴 수 있는 호출은 언제나 그 스레드로 보내고,
    /// 읽기는 쉬고 줄이 비었으면 부른 스레드에서 바로 돌린다 (G498). 한 번에 한 스레드만 안쪽을 부르고 낸 순서를 지킨다.
    /// 연 세션과 봇도 같은 줄에 선다. 호스트 함수는 이 스레드에서 불리므로 Unity 객체를 만지지 않는다 (G497).
    /// </summary>
    public sealed class KernelThread : IHostOperator, IDisposable
    {
        // 식 안의 재귀가 C# 스택을 쓴다: 천장 300단이 Debug로 약 700KB (G452)
        private const int StackBytes = 8 * 1024 * 1024;

        private readonly IHostOperator _inner;
        private readonly object _gate = new object();
        private readonly Queue<Work> _queue = new Queue<Work>();
        private readonly Thread _thread;
        private bool _busy;
        private string? _running;
        private int _owner;
        private bool _closed;

        public KernelThread(IHostOperator inner)
        {
            _inner = inner;
            _thread = new Thread(Loop, StackBytes) { IsBackground = true, Name = "Kesa kernel" };
            _thread.Start();
        }

        /// <summary>지금 도는 호출의 이름. 쉬고 있으면 null. 얼마나 오래인지는 호스트가 자기 시계로 잰다 (G496).</summary>
        public string? Running
        {
            get
            {
                lock (_gate) return _running;
            }
        }

        /// <summary>줄을 서서 기다리는 호출 수.</summary>
        public int Queued
        {
            get
            {
                lock (_gate) return _queue.Count;
            }
        }

        /// <summary>새 호출을 받지 않는다. 이미 줄 선 호출은 끝까지 돈다.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                _closed = true;
                Monitor.PulseAll(_gate);
            }
        }

        // ---- 운영 ----

        public ValueTask<IHostSession> Open(string connection) =>
            Read(nameof(Open), async () => (IHostSession)new Session(this, await _inner.Open(connection)));

        public ValueTask<BridgeContent> Content() => Read(nameof(Content), () => _inner.Content());
        public ValueTask<IReadOnlyList<BridgeSeat>> SeatChoices() => Read(nameof(SeatChoices), () => _inner.SeatChoices());
        public ValueTask Seat(long entity, string connection, bool ai = false) => Heavy(nameof(Seat), () => _inner.Seat(entity, connection, ai));
        public ValueTask Unseat(long entity) => Heavy(nameof(Unseat), () => _inner.Unseat(entity));
        public ValueTask<BridgeAdvance> Advance(int ticks) => Heavy(nameof(Advance), () => _inner.Advance(ticks));
        public ValueTask<BridgeProblems> Problems(long since) => Read(nameof(Problems), () => _inner.Problems(since));
        public ValueTask<byte[]> Save() => Heavy(nameof(Save), () => _inner.Save());
        public ValueTask<BridgeLoad> Load(byte[] save) => Heavy(nameof(Load), () => _inner.Load(save));

        // ---- 줄 ----

        private abstract class Work
        {
            protected Work(string name) => Name = name;
            public string Name { get; }
            public abstract void Run();
        }

        private sealed class Work<T> : Work
        {
            private readonly Func<ValueTask<T>> _call;

            // 이어 하기를 이 스레드에서 돌리지 않는다: 부른 쪽 코드가 커널 스레드에서 돌면 안 된다
            public readonly TaskCompletionSource<T> Done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

            public Work(string name, Func<ValueTask<T>> call) : base(name) => _call = call;

            public override void Run()
            {
                try
                {
                    var pending = _call();
                    Done.SetResult(pending.IsCompleted ? pending.Result : pending.AsTask().GetAwaiter().GetResult());
                }
                catch (Exception e)
                {
                    Done.SetException(e);
                }
            }
        }

        private void Loop()
        {
            int me = Thread.CurrentThread.ManagedThreadId;
            while (true)
            {
                Work work;
                lock (_gate)
                {
                    while (_busy || _queue.Count == 0)
                    {
                        if (_closed && !_busy && _queue.Count == 0) return;
                        Monitor.Wait(_gate);
                    }
                    work = _queue.Dequeue();
                    Take(work.Name, me);
                }
                work.Run();
                Release();
            }
        }

        private void Take(string name, int thread)
        {
            _busy = true;
            _running = name;
            _owner = thread;
        }

        private void Release()
        {
            lock (_gate)
            {
                _busy = false;
                _running = null;
                _owner = 0;
                Monitor.PulseAll(_gate);
            }
        }

        private ValueTask Heavy(string name, Func<ValueTask> call) =>
            new ValueTask(Heavy(name, async () =>
            {
                await call();
                return true;
            }).AsTask());

        private ValueTask<T> Heavy<T>(string name, Func<ValueTask<T>> call)
        {
            int me = Thread.CurrentThread.ManagedThreadId;
            Work<T> work;
            lock (_gate)
            {
                if (_closed) throw new ObjectDisposedException(nameof(KernelThread));
                // 커널 스레드 안에서 다시 부르면(봇이 받은 세션 등) 줄에 서면 자기를 기다린다
                if (_busy && _owner == me) return call();
                work = new Work<T>(name, call);
                _queue.Enqueue(work);
                Monitor.PulseAll(_gate);
            }
            return new ValueTask<T>(work.Done.Task);
        }

        private ValueTask Read(string name, Func<ValueTask> call) =>
            new ValueTask(Read(name, async () =>
            {
                await call();
                return true;
            }).AsTask());

        private ValueTask<T> Read<T>(string name, Func<ValueTask<T>> call)
        {
            int me = Thread.CurrentThread.ManagedThreadId;
            lock (_gate)
            {
                if (_closed) throw new ObjectDisposedException(nameof(KernelThread));
                if (_busy && _owner == me) return call();
                if (_busy || _queue.Count > 0)
                {
                    var work = new Work<T>(name, call);
                    _queue.Enqueue(work);
                    Monitor.PulseAll(_gate);
                    return new ValueTask<T>(work.Done.Task);
                }
                Take(name, me);
            }
            ValueTask<T> pending;
            try
            {
                pending = call();
            }
            catch
            {
                Release();
                throw;
            }
            if (pending.IsCompleted)
            {
                Release();
                return pending;
            }
            // 안쪽이 정말 기다리면 이 스레드의 다음 호출은 다시 부름이 아니다: 줄에 서게 한다
            lock (_gate) _owner = 0;
            return new ValueTask<T>(ReleaseAfter(pending));
        }

        private async Task<T> ReleaseAfter<T>(ValueTask<T> pending)
        {
            try
            {
                return await pending.ConfigureAwait(false);
            }
            finally
            {
                Release();
            }
        }

        private IHostSession Unwrap(IHostSession me) => me is Session s && s.Owner == this ? s.Inner : me;

        // ---- 세션 ----

        private sealed class Session : IHostSession
        {
            public Session(KernelThread owner, IHostSession inner)
            {
                Owner = owner;
                Inner = inner;
            }

            public KernelThread Owner { get; }
            public IHostSession Inner { get; }
            public string Connection => Inner.Connection;

            public ValueTask<IReadOnlyList<BridgeEntity>> Seats() => Owner.Read(nameof(Seats), () => Inner.Seats());
            public ValueTask<long> Tick() => Owner.Read(nameof(Tick), () => Inner.Tick());
            public ValueTask<IReadOnlyList<BridgeCommand>> Commands() => Owner.Read(nameof(Commands), () => Inner.Commands());
            public ValueTask<IReadOnlyList<BridgeCommand>> UiActions() => Owner.Read(nameof(UiActions), () => Inner.UiActions());

            public ValueTask<string?> CheckCall(string function, int argumentCount) =>
                Owner.Read(nameof(CheckCall), () => Inner.CheckCall(function, argumentCount));

            public ValueTask<BridgeCall> Call(string key, string function, IReadOnlyList<BridgeValue> arguments) =>
                Owner.Read(nameof(Call), () => Inner.Call(key, function, arguments));

            public ValueTask<IReadOnlyList<string>> Changed() => Owner.Read(nameof(Changed), () => Inner.Changed());
            public ValueTask Unbind(string key) => Owner.Read(nameof(Unbind), () => Inner.Unbind(key));
            public ValueTask<BridgeWorldObjects> WorldObjects(long since) => Owner.Read(nameof(WorldObjects), () => Inner.WorldObjects(since));

            public ValueTask<BridgeWorldObject?> WorldObject(string key, long entity) =>
                Owner.Read(nameof(WorldObject), () => Inner.WorldObject(key, entity));

            public ValueTask<BridgeWorldMarks> WorldMarks(long since) => Owner.Read(nameof(WorldMarks), () => Inner.WorldMarks(since));
            public ValueTask<BridgeWorldFx> WorldFx(long since) => Owner.Read(nameof(WorldFx), () => Inner.WorldFx(since));

            // 판을 누르면 커맨드가 나갈 수 있다
            public ValueTask<BridgeResult?> WorldInput(string input, IReadOnlyList<long> entities, BridgeWhere? place = null) =>
                Owner.Heavy(nameof(WorldInput), () => Inner.WorldInput(input, entities, place));

            public ValueTask Cursor(string space, BridgeValue? place) => Owner.Read(nameof(Cursor), () => Inner.Cursor(space, place));
            public ValueTask Drag(string input, BridgeValue? value) => Owner.Read(nameof(Drag), () => Inner.Drag(input, value));
            public ValueTask<IReadOnlyList<BridgeWorldInput>> WorldInputs() => Owner.Read(nameof(WorldInputs), () => Inner.WorldInputs());
            public ValueTask<IReadOnlyList<BridgeListed>> Entities() => Owner.Read(nameof(Entities), () => Inner.Entities());
            public ValueTask<IReadOnlyList<BridgeComponent>?> Read(long entity) => Owner.Read(nameof(Read), () => Inner.Read(entity));
            public ValueTask<IReadOnlyList<BridgeRequest>> OpenRequests() => Owner.Read(nameof(OpenRequests), () => Inner.OpenRequests());
            public ValueTask<IReadOnlyList<BridgeRequest>> UndrawnRequests() => Owner.Read(nameof(UndrawnRequests), () => Inner.UndrawnRequests());

            public ValueTask<BridgeMoves> LegalResponses(long request, int max) =>
                Owner.Read(nameof(LegalResponses), () => Inner.LegalResponses(request, max));

            public ValueTask<BridgeMoves> LegalMoves(string command, IReadOnlyDictionary<string, BridgeValue> given, int max) =>
                Owner.Read(nameof(LegalMoves), () => Inner.LegalMoves(command, given, max));

            public ValueTask<BridgeMoves> LegalUiMoves(string action, IReadOnlyDictionary<string, BridgeValue> given, int max) =>
                Owner.Read(nameof(LegalUiMoves), () => Inner.LegalUiMoves(action, given, max));

            public ValueTask<BridgeResult> Check(string name, IReadOnlyDictionary<string, BridgeValue> arguments) =>
                Owner.Read(nameof(Check), () => Inner.Check(name, arguments));

            public ValueTask<long> Version() => Owner.Read(nameof(Version), () => Inner.Version());
            public ValueTask<long> UiVersion() => Owner.Read(nameof(UiVersion), () => Inner.UiVersion());

            public ValueTask<BridgeResult> Deliver(string command, IReadOnlyDictionary<string, BridgeValue> arguments) =>
                Owner.Heavy(nameof(Deliver) + " " + command, () => Inner.Deliver(command, arguments));

            public ValueTask<BridgeResult> Submit(string command, IReadOnlyDictionary<string, BridgeValue> arguments) =>
                Owner.Heavy(nameof(Submit) + " " + command, () => Inner.Submit(command, arguments));

            public ValueTask<BridgeResult> Respond(long request, string command, IReadOnlyDictionary<string, BridgeValue> arguments) =>
                Owner.Heavy(nameof(Respond) + " " + command, () => Inner.Respond(request, command, arguments));

            // 화면 동작은 커맨드를 낼 수 있다
            public ValueTask<BridgeResult> Act(string action, IReadOnlyDictionary<string, BridgeValue> arguments) =>
                Owner.Heavy(nameof(Act) + " " + action, () => Inner.Act(action, arguments));

            public ValueTask<IReadOnlyList<BridgeBot>> Bots() => Owner.Read(nameof(Bots), () => Inner.Bots());

            public ValueTask<IScriptBot> Bot(string bot, long entity, IReadOnlyDictionary<string, BridgeValue>? settings = null, long? seed = null,
                int? stepBudget = null) =>
                Owner.Heavy(nameof(Bot), async () => (IScriptBot)new ScriptBot(Owner, await Inner.Bot(bot, entity, settings, seed, stepBudget)));

            public ValueTask<IScriptBot> LoadBot(byte[] saved, int? stepBudget = null) =>
                Owner.Heavy(nameof(LoadBot), async () => (IScriptBot)new ScriptBot(Owner, await Inner.LoadBot(saved, stepBudget)));
        }

        // ---- 봇 ----

        private sealed class ScriptBot : IScriptBot
        {
            private readonly KernelThread _owner;
            private readonly IScriptBot _inner;

            public ScriptBot(KernelThread owner, IScriptBot inner)
            {
                _owner = owner;
                _inner = inner;
            }

            public string Bot => _inner.Bot;
            public long Entity => _inner.Entity;
            public IReadOnlyList<BridgeReason> LastProblems => _inner.LastProblems;

            // 받은 세션이 이 감싸기의 것이면 안쪽을 넘긴다: 커널 스레드에서 감싼 세션을 부르지 않게
            public ValueTask<bool> Act(IHostSession me) => _owner.Heavy("bot " + _inner.Bot, () => _inner.Act(_owner.Unwrap(me)));
            public ValueTask<byte[]> Save() => _owner.Heavy("bot " + _inner.Bot + " save", () => _inner.Save());
        }
    }
}
