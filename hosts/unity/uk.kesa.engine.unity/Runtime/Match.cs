#nullable enable
using System;
using Kesa.Engine.Bridge;
using Kesa.Engine.Bridge.Local;
using Kesa.Engine.Runtime;
using Kesa.Engine.Ui;

namespace Kesa.Engine.Unity
{
    /// <summary>
    /// 같은 프로세스에서 도는 판 하나 (G353). 연결마다 <see cref="Host"/>로 세션을 연다. 기본으로 커널이 작업 스레드에서 돈다 (G499).
    /// </summary>
    public sealed class Match : IDisposable
    {
        private readonly World _world;
        private readonly KernelThread? _kernel;
        private readonly IHostOperator _host;
        private bool _started;

        internal Match(LoadedMods mods, World world, LocalHost local, bool kernelThread)
        {
            Mods = mods;
            _world = world;
            _kernel = kernelThread ? new KernelThread(local) : null;
            _host = (IHostOperator?)_kernel ?? local;
        }

        public LoadedMods Mods { get; }

        /// <summary>
        /// 판 준비(시작 커맨드, 자리 찾기)에 쓰는 커널의 세계. 작업 스레드가 켜져 있으면 <see cref="Host"/>를 꺼낸 뒤에는 읽을 수 없다:
        /// 그 뒤로 판은 커널 스레드가 만진다.
        /// </summary>
        public World World
        {
            get
            {
                if (_started && _kernel != null)
                {
                    throw new InvalidOperationException("the match has started on the kernel thread; read and change it through Match.Host, " +
                                                        "and prepare the world before taking Host (spec-gaps G499)");
                }
                return _world;
            }
        }

        public IHostOperator Host
        {
            get
            {
                _started = true;
                return _host;
            }
        }

        /// <summary>커널이 작업 스레드에서 도나. WebGL이나 <c>NewMatch(seed, kernelThread: false)</c>면 거짓이다.</summary>
        public bool OnKernelThread => _kernel != null;

        /// <summary>지금 커널이 도는 호출의 이름(쉬면 null). 오래 이어지면 로딩을 띄운다: 얼마나 오래인지는 게임의 시계로 잰다 (G496).</summary>
        public string? Running => _kernel?.Running;

        /// <summary>한 연결의 판 위 그림 (G412). 프레임마다 <see cref="LookBoard.RefreshAsync"/>를 부른다.</summary>
        public LookBoard Board(IHostSession session, ILookRenderer renderer) =>
            new LookBoard(session, new LookStage(Mods.Looks, renderer, Mods.Inputs, Mods.Format), Mods.Presentation);

        /// <summary>커널 스레드를 멈춘다(이미 낸 호출은 끝까지 돈다).</summary>
        public void Dispose() => _kernel?.Dispose();
    }
}
