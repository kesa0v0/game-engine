#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Kesa.Engine.Bridge;
using Kesa.Engine.Diagnostics;
using Kesa.Engine.Runtime;
using Kesa.Engine.Script;
using Kesa.Engine.Ui;
using Kesa.Engine.Unity;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

/// <summary>
/// 데모: 저장소의 <c>samples/skirmish</c>를 같은 프로세스에서 돌리고 그 UXML 화면을 UIDocument에 올린다 (spec-gaps G323·G347).
/// 프레임마다 영수증이 바뀐 곳만 다시 그린다. 판 위 표시(<c>looks/</c>)는 이 GameObject 아래 <c>Board</c>에 그린다 (G412).
/// </summary>
public sealed class KesaDemo : MonoBehaviour
{
    [Tooltip("모드 폴더. 프로젝트 폴더 기준 상대 경로")]
    [SerializeField] private string modsFolder = "../../../samples/skirmish";

    [Tooltip("켤 모드 id. 목록 순이 로드 순서다. 비우면 모드 폴더의 모드를 다 켠다 (2D만 보려면 skirmish 하나)")]
    [SerializeField] private string[] enabledMods = new string[0];

    [Tooltip("판을 시작하는 커맨드 (없으면 비움)")]
    [SerializeField] private string startCommand = "skirmish.Start";

    [Tooltip("화면 UXML. 모드 폴더 안의 경로 (나중에 로드된 모드가 이김)")]
    [SerializeField] private string screen = "ui/screen.uxml";

    [Tooltip("이 연결이 앉을 진영의 Def")]
    [SerializeField] private string seatDef = "skirmish:Red";

    [SerializeField] private string connection = "me";

    [Tooltip("AI 봇이 앉을 진영의 Def (없으면 비움)")]
    [SerializeField] private string botSeatDef = "skirmish:Blue";

    [Tooltip("그 진영을 맡을 모드의 @bot")]
    [SerializeField] private string botName = "skirmish.skirmisher";

    [Tooltip("봇이 한 수를 두고 다음 수까지 기다리는 초 (수를 눈으로 따라가게)")]
    [SerializeField] private float botDelay = 0.6f;

    [Tooltip("질문이 열리고 닫힐 때 콘솔에 적는다")]
    [SerializeField] private bool logQuestions = true;

    [Tooltip("판 연출(효과·옮기기·모델 애니메이션)의 재생 속도. 0.25면 4배 느리게 (눈으로 확인할 때)")]
    [SerializeField, Range(0.05f, 2f)] private float playbackSpeed = 1f;

    private float _playbackCarry;

    [Tooltip("누른 채 이만큼(픽셀) 움직이면 누름이 아니라 끌기다 (G485). uGUI의 pixelDragThreshold와 같은 뜻")]
    [SerializeField] private float dragThreshold = 10f;

    private Vector2 _pressAt;

    [SerializeField] private string[] languages = { "ko", "en" };

    [Tooltip("판을 볼 View 이름 (모드의 .view.xml)")]
    [SerializeField] private string view = "main";

    private UiInterpreter? _ui;
    private LookBoard? _board;
    private GameObjectLookRenderer? _boardRenderer;
    private BoardCamera? _camera;
    private Vector2? _panFrom;
    private ModInputs? _inputs;
    private VisualElement? _root;
    private int _boardProblems;
    private BotSeat? _bot;
    private IScriptBot? _botScript;
    private IHostOperator? _host;
    private Match? _game;
    private Label? _busy;
    private float _busyFor;
    private long _problemsSeen;
    private string _botProblems = "";
    private long _questionsAt = -1;
    private readonly SortedDictionary<long, string> _questions = new SortedDictionary<long, string>();
    private float _botNext;
    private bool _wasHolding;
    private bool _refreshing;

    /// <summary>이 연결의 세션 (확인용).</summary>
    public IHostSession? Session { get; private set; }

    private async void Start()
    {
        var document = GetComponent<UIDocument>();
        try
        {
            await Begin(document.rootVisualElement);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
    }

    /// <summary>판을 열고 화면을 <paramref name="root"/>에 올린다.</summary>
    public async Task Begin(VisualElement root)
    {
        var mods = LoadedMods.Load(Path.GetFullPath(Path.Combine(Application.dataPath, "..", modsFolder)), languages,
            enabled: enabledMods.Length == 0 ? null : enabledMods);
        foreach (var d in mods.Diagnostics)
            if (d.Severity != Severity.Info) Debug.LogWarning("Kesa mods: " + d);
        foreach (var p in mods.Looks.Problems) Debug.LogWarning("Kesa looks: " + p);
        foreach (var p in mods.Inputs.Problems) Debug.LogWarning("Kesa inputs: " + p);
        if (mods.Disabled.Count > 0) Debug.LogWarning("Kesa mods disabled by errors: " + string.Join(", ", mods.Disabled));
        var game = mods.NewMatch(1);
        _game = game;
        // 판 준비는 World로 하고, 그 뒤로는 Host로만 (커널이 작업 스레드에서 돈다, G499)
        var world = game.World;
        if (startCommand.Length > 0 && !world.Submit("host", startCommand, new Dictionary<string, Value>()).Succeeded)
            throw new InvalidOperationException("the start command '" + startCommand + "' was refused");

        var seat = world.SeatChoices().FirstOrDefault(id => world.DefOf(id) == seatDef);
        if (seat.Value == 0) throw new InvalidOperationException("no seat with the Def '" + seatDef + "'");
        string? seatDefId = world.DefOf(seat);
        var botSeat = botSeatDef.Length > 0 ? world.SeatChoices().FirstOrDefault(id => world.DefOf(id) == botSeatDef) : default;
        if (botSeatDef.Length > 0 && botSeat.Value == 0)
            throw new InvalidOperationException("no seat with the Def '" + botSeatDef + "' for the bot");
        _host = game.Host;
        await game.Host.Seat(seat.Value, connection);
        var session = await game.Host.Open(connection);
        Session = session;
        foreach (var p in mods.Inputs.CheckHandlers(await session.WorldInputs(), mods.Looks.Spaces.Keys)) Debug.LogWarning("Kesa inputs: " + p);

        // 빈자리는 질문에 아무도 답하지 않아 판이 멈추므로 봇을 앉힌다 (G366)
        if (botSeatDef.Length > 0)
        {
            await game.Host.Seat(botSeat.Value, "bot", ai: true);
            var botSession = await game.Host.Open("bot");
            _botScript = await botSession.Bot(botName, botSeat.Value);
            _bot = new BotSeat(botSession, _botScript, maxActs: 1);
        }

        // 게임이 주는 기본 테마(Assets/Resources/KesaDemo.uss)는 맨 바깥에, 화면의 모양은 모드의 USS가 준다 (G362)
        var style = Resources.Load<StyleSheet>("KesaDemo");
        if (style != null) root.styleSheets.Add(style);
        var renderer = new UiToolkitRenderer(root, mods.Assets);
        var ui = new UiInterpreter(session, renderer, mods.Format, mods.Assets.LoadText);
        string? uxml = mods.Assets.LoadText(screen);
        if (uxml == null) throw new FileNotFoundException("the screen '" + screen + "' was not found in the mods");
        var read = UxmlReader.Read(screen, uxml);
        if (!read.Succeeded) throw new InvalidOperationException(string.Join("\n", read.Problems));
        var document = read.Document!;
        var arguments = new Dictionary<string, BridgeValue>();
        if (document.SeatParameter != null) arguments[document.SeatParameter] = new BridgeEntity(seat.Value, seatDefId);
        var mounted = await ui.MountAsync(document, arguments);
        if (mounted.Problems.Count > 0) throw new InvalidOperationException(string.Join("\n", mounted.Problems));
        ui.ActionResult += (name, result) =>
        {
            if (!result.Succeeded) Debug.LogWarning("Kesa: " + name + " -> " + result);
        };
        _ui = ui;

        var board = new GameObject("Board");
        board.transform.SetParent(transform, false);
        _boardRenderer = new GameObjectLookRenderer(board.transform, mods.Assets);
        _board = game.Board(session, _boardRenderer);
        // staged면 효과를 보이는 동안 화면도 붙잡는다 (G430)
        ui.Hold = _board;
        _inputs = new ModInputs(mods.Inputs);
        _root = root;
        // 커널이 오래 일하면 띄운다 (G496)
        _busy = new Label("…") { pickingMode = PickingMode.Ignore };
        _busy.style.position = Position.Absolute;
        _busy.style.right = 12;
        _busy.style.bottom = 12;
        _busy.style.display = DisplayStyle.None;
        root.Add(_busy);
        // 모델(PBR 재질)은 빛이 없으면 거의 검다
        if (FindFirstObjectByType<Light>() == null)
        {
            var sun = new GameObject("Kesa Sun").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
        }
        var camera = Camera.main;
        if (camera != null)
        {
            if (!mods.Looks.Views.TryGetValue(view, out var declared))
                Debug.LogWarning("Kesa: no .view.xml declares the view '" + view + "' (views: " + string.Join(", ", mods.Looks.Views.Keys) + ")");
            else if ((_camera = BoardCameras.Standard().Start(camera, board.transform, declared)) == null)
                Debug.LogWarning("Kesa: the view '" + view + "' uses the rig '" + declared.Rig + "', which this demo does not drive");
        }
        await RefreshBoard();
    }

    /// <summary>
    /// 패널 요소가 받지 않은 누름을 판에 넘긴다 (G395·G419·G422: 표시가 먼저, 다음 엔티티, 다음 빈 자리). 확인용: 누르고 그 자리에서 뗀 것과 같다
    /// (플레이 중에는 <see cref="PointBoard"/>가 뗄 때 낸다, G485).
    /// </summary>
    public async Task PressBoard(string input, Vector3 screenPoint)
    {
        var camera = Camera.main;
        if (_board == null || _boardRenderer == null || camera == null) return;
        if (OverPanel(screenPoint)) return;
        var ray = camera.ScreenPointToRay(screenPoint);
        var result = await _board.InputAsync(input, _boardRenderer.KeysAt(ray), _boardRenderer.PlaceAt(_board.Stage, ray));
        if (result != null && !result.Succeeded) Debug.LogWarning("Kesa board press -> " + result);
        if (_ui != null) await _ui.RefreshAsync();
    }

    /// <summary>
    /// 커서와 이번 프레임에 눌린 입력을 판에 넘긴다 (G485~G490). 키보드 입력은 바로 가고, 포인터 단추는 뗄 때 누름으로 가거나 문턱을 넘으면 끌기가 된다.
    /// 패널 위는 판 밖으로 본다.
    /// </summary>
    private async Task PointBoard(IReadOnlyList<string> pressed, Vector2 screenPoint)
    {
        var camera = Camera.main;
        if (_board == null || _boardRenderer == null || camera == null) return;
        bool overPanel = OverPanel(screenPoint);
        var ray = camera.ScreenPointToRay(screenPoint);
        var place = overPanel ? null : _boardRenderer.PlaceAt(_board.Stage, ray);
        await _board.PointAsync(place);
        if (pressed.Count > 0 && !overPanel)
        {
            bool waiting = _board.Pressing;
            foreach (var result in await _board.PressedAsync(pressed, _boardRenderer.KeysAt(ray), place)) Warn(result);
            if (!waiting && _board.Pressing) _pressAt = screenPoint;
        }
        if (_board.Pressing && Vector2.Distance(_pressAt, screenPoint) > dragThreshold) await _board.DragAsync();
        if ((_board.Pressing || _board.Dragging) && !ModInputs.PointerHeld)
            foreach (var result in await _board.ReleaseAsync()) Warn(result);

        static void Warn(BridgeResult result)
        {
            if (!result.Succeeded) Debug.LogWarning("Kesa board input -> " + result);
        }
    }

    private async Task RefreshBoard()
    {
        if (_board == null) return;
        await _board.RefreshAsync();
        var problems = _board.Stage.Problems;
        for (; _boardProblems < problems.Count; _boardProblems++) Debug.LogWarning("Kesa board: " + problems[_boardProblems]);
    }

    /// <summary>판 그림을 다 읽을 때까지 기다린다 (확인용: 편집 모드에서는 프레임이 돌지 않음, G392).</summary>
    public async Task WaitPictures()
    {
        if (_boardRenderer == null) return;
        var until = DateTime.UtcNow.AddSeconds(30);
        // 모델(glTFast)은 에디터 프레임을 타고 읽으므로 막지 않고 양보한다
        while (_boardRenderer.LoadingPictures && DateTime.UtcNow < until)
        {
            _boardRenderer.FinishPictures();
            await Task.Yield();
        }
        _boardRenderer.FaceCamera();
    }

    /// <summary>화면 오류, 봇이 거절당한 이유, 열리고 닫힌 질문을 콘솔에 적는다. 같은 것은 바뀔 때만.</summary>
    private async Task LogChanges()
    {
        if (_ui != null && _ui.Errors.Count > 0)
        {
            foreach (var e in _ui.Errors) Debug.LogWarning("Kesa screen: " + e);
            _ui.ClearErrors();
        }
        if (_host != null)
        {
            var found = await _host.Problems(_problemsSeen);
            _problemsSeen = found.Stamp;
            if (found.Missed) Debug.LogWarning("Kesa: some older problems were dropped");
            foreach (var p in found.Items) Debug.LogWarning("Kesa: " + p);
        }
        if (_botScript != null)
        {
            string problems = string.Join("\n", _botScript.LastProblems);
            if (problems != _botProblems && problems.Length > 0) Debug.LogWarning("Kesa bot " + _botScript.Bot + ":\n" + problems);
            _botProblems = problems;
        }
        if (!logQuestions || Session == null) return;
        long version = await Session.Version();
        if (version == _questionsAt) return;
        _questionsAt = version;
        var open = new SortedDictionary<long, string>();
        foreach (var q in await Session.OpenRequests())
            open[q.Id] = "'" + q.Name + "' #" + q.Id + " for " + string.Join(", ", q.Who.Select(w => w.Def ?? "#" + w.Id));
        foreach (var pair in open)
            if (!_questions.ContainsKey(pair.Key)) Debug.Log("Kesa question opened: " + pair.Value);
        foreach (var pair in _questions)
            if (!open.ContainsKey(pair.Key)) Debug.Log("Kesa question closed: " + pair.Value);
        _questions.Clear();
        foreach (var pair in open) _questions[pair.Key] = pair.Value;
    }

    /// <summary>판의 시간(효과·옮기기·연출 단계)을 넘긴다 (확인용: 편집 모드에서는 프레임이 돌지 않음).</summary>
    public void Pass(long milliseconds) => _board?.Advance(milliseconds);

    /// <summary>봇이 할 일을 기다리지 않고 모두 하고 화면을 다시 그린다 (확인용).</summary>
    public async Task Step()
    {
        if (_bot != null)
            while (await _bot.Run() > 0) { }
        if (_ui != null) await _ui.RefreshAsync();
        await RefreshBoard();
        await LogChanges();
    }

    /// <summary>staged는 화면이 따라잡을 때까지 기다리므로(G437) 시간을 넘겨 다 따라잡게 한다 (확인용).</summary>
    public async Task Finish()
    {
        while (_board?.Holding == true)
        {
            _board.Advance(1000);
            if (_ui != null) await _ui.RefreshAsync();
            await RefreshBoard();
        }
    }

    // 가운데 버튼으로 끌어 옮기고 휠로 확대한다: 왼쪽은 고르기, 오른쪽은 살피기라 비켜 둔다
    private void MoveCamera()
    {
        var mouse = Mouse.current;
        if (_camera == null || mouse == null) return;
        var at = mouse.position.ReadValue();
        if (mouse.middleButton.wasPressedThisFrame && !OverPanel(at)) _panFrom = at;
        if (!mouse.middleButton.isPressed) _panFrom = null;
        if (_panFrom is Vector2 from && from != at)
        {
            _camera.Pan(from, at);
            _panFrom = at;
        }
        float wheel = mouse.scroll.ReadValue().y;
        // 휠 한 눈금의 값이 플랫폼·설정마다 달라(1 또는 120) 방향만 쓴다
        if (wheel != 0 && !OverPanel(at)) _camera.Zoom(Mathf.Sign(wheel));
    }

    private bool OverPanel(Vector2 screenPoint)
    {
        var panel = _root?.panel;
        if (panel == null) return false;
        var picked = panel.Pick(RuntimePanelUtils.ScreenToPanel(panel, new Vector2(screenPoint.x, Screen.height - screenPoint.y)));
        return picked != null && picked != _root && picked != panel.visualTree;
    }

    private void OnDestroy()
    {
        _inputs?.Dispose();
        _game?.Dispose();
    }

    private async void Update()
    {
        if (_ui == null) return;
        // 시간과 로딩 표시는 매 프레임 한다: 커널이 바쁜 동안 아래의 갱신은 그 일을 기다린다 (G494)
        // 느리게 돌리면 한 프레임이 1밀리초 밑일 수 있어 남은 것을 이어 센다
        _playbackCarry += Time.deltaTime * 1000f * playbackSpeed;
        long step = (long)_playbackCarry;
        _playbackCarry -= step;
        _board?.Advance(step);
        _busyFor = _game?.Running != null ? _busyFor + Time.deltaTime : 0f;
        if (_busy != null) _busy.style.display = _busyFor > 0.2f ? DisplayStyle.Flex : DisplayStyle.None;
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            // 끄는 중이면 ESC는 끌기를 그만둔다. 창이 ESC를 받지 않으면(거짓) 게임이 자기 메뉴를 열 자리다
            if (Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame)
            {
                if (_board != null && (_board.Pressing || _board.Dragging)) await _board.CancelPointerAsync();
                else await _ui.Windows.Escape();
            }
            MoveCamera();
            // 키 입력도 커서 아래로 간다 (G416: 가리킨 유닛에 F)
            if (_inputs != null && Pointer.current != null) await PointBoard(_inputs.PressedThisFrame(), Pointer.current.position.ReadValue());
            // 연출을 붙잡는 동안 봇은 쉬고, 놓은 뒤에도 한 박자 쉰다 (G399)
            bool holding = _board?.Holding == true;
            if (_wasHolding && !holding) _botNext = Time.time + botDelay;
            _wasHolding = holding;
            if (_bot != null && _board?.Holding != true && Time.time >= _botNext && await _bot.Run() > 0) _botNext = Time.time + botDelay;
            await _ui.RefreshAsync();
            await RefreshBoard();
            await LogChanges();
        }
        catch (Exception e)
        {
            Debug.LogException(e);
        }
        finally
        {
            _refreshing = false;
        }
    }
}
