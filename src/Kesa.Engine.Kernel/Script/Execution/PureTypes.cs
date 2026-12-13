using System;
using System.Collections.Generic;
using Kesa.Engine.Diagnostics;

namespace Kesa.Engine.Script
{
    /// <summary>
    /// 순수 함수 실행 중의 오류 (spec-gaps G95~G103). 코드는 <c>RUN</c> 영역이다. 호스트가 값을 읽다가 던질 때는 위치가 비어 있고,
    /// 실행기가 오류가 난 식의 위치와 호출 흔적을 채운다.
    /// </summary>
    public sealed class ScriptRuntimeException : Exception
    {
        private readonly List<string> _trace = new List<string>();

        public ScriptRuntimeException(string code, string message, string? hint = null, Exception? inner = null)
            : base(message, inner)
        {
            Code = code;
            Hint = hint;
        }

        public string Code { get; }
        public string? Hint { get; }

        /// <summary>오류가 난 식의 위치. 아직 모르면 <see cref="SourceSpan.None"/>.</summary>
        public SourceSpan Span { get; internal set; }

        /// <summary>
        /// 호출 흔적, 안쪽부터: "이름 (호출한 위치)"와, 다른 <c>derived</c>를 읽다가 난 오류면 그 경계의 "reading …"과
        /// 바깥 함수들 (G105 보강). 실행 단위마다 자기 프레임을 한 번씩 덧붙인다.
        /// </summary>
        public IReadOnlyList<string> Trace => _trace;

        /// <summary>마지막으로 프레임을 덧붙인 실행 단위 (같은 실행 안에서 거듭 붙이지 않게).</summary>
        internal object? TracedBy { get; set; }

        internal void AddTrace(string line) => _trace.Add(line);

        public override string ToString() =>
            Code + ": " + Message + (Span.Line > 0 ? " at " + Span : "") + (Hint == null ? "" : " (" + Hint + ")");
    }

    /// <summary>
    /// 평가 단계 계량기 (spec-gaps G101). 실행 하나가 새로 만들어 쓰고, 호스트가 최상위 읽기 하나 동안 같은 계량기를 넘기면
    /// 그 안의 중첩 실행(다른 <c>derived</c> 읽기)이 남은 단계를 이어서 쓴다.
    /// </summary>
    public sealed class StepMeter
    {
        public StepMeter(int budget) => Budget = budget;

        public int Budget { get; }

        /// <summary>지금까지 쓴 단계 수.</summary>
        public int Used { get; internal set; }
    }

    /// <summary>
    /// 함수 본문이 이름을 찾는 모드 최상위 이름 공간 (같은 모드의 함수·상수). 한 실행기가 사는 동안 같은 (모드, 이름)은 같은 값이어야 한다:
    /// 실행기가 이름 자리마다 찾은 값을 기억한다(<see cref="NameExpr.Cache"/>). 로드가 끝난 모드 최상위는 바뀌지 않으므로 월드에서는 늘 맞다.
    /// </summary>
    public interface IScriptGlobals
    {
        Value? Lookup(string mod, string name);

        /// <summary>그 모드에서 <see cref="Lookup"/>이 찾는 이름들: 실행 중 이름 오류의 "혹시 …?" 후보.</summary>
        IEnumerable<string> Names(string mod);
    }

    /// <summary>
    /// <c>x.name</c>을 받는 런타임 값 (엔티티의 컴포넌트, 기여 행 등). 읽을 수 없으면
    /// <see cref="ScriptRuntimeException"/>을 던진다.
    /// </summary>
    public interface IRuntimeAttributes
    {
        Value GetAttribute(string name);
    }

    /// <summary>
    /// <c>x.name = 값</c>을 받는 런타임 값 (엔티티 컴포넌트, 키 컴포넌트의 줄). 커맨드 본문에서만 불린다 (spec-gaps G117·G132).
    /// 쓸 수 없으면 <see cref="ScriptRuntimeException"/>을 던진다.
    /// </summary>
    public interface IRuntimeAssignable
    {
        void SetAttribute(string name, Value value);
    }

    /// <summary>
    /// UI 로컬 기록 하나 (<c>ui.Selection</c>, spec-gaps G279). 칸 쓰기는 게임 쓰기가 아니라 UI 쓰기 모드 프레임(<see cref="Frame.UiWritable"/>)의 것이다.
    /// </summary>
    internal interface IUiRecord : IRuntimeAssignable
    {
    }

    /// <summary>
    /// 속성 자리(<see cref="AttributeExpr"/>)를 받아 그 자리의 캐시(<see cref="AttributeExpr.Cache"/>)를 쓰는 런타임 값.
    /// 결과는 <see cref="IRuntimeAttributes.GetAttribute"/>와 같아야 한다: 이름을 문자열로 다시 찾지 않을 뿐이다.
    /// </summary>
    internal interface ISiteAttributes
    {
        Value GetAttribute(AttributeExpr site);
    }

    /// <summary><see cref="ISiteAttributes"/>의 쓰기 쪽. 결과는 <see cref="IRuntimeAssignable.SetAttribute"/>와 같다.</summary>
    internal interface ISiteAssignable
    {
        void SetAttribute(AttributeExpr site, Value value);
    }

    /// <summary>
    /// <c>cost</c>·<c>pay</c>의 첫 자리가 가리키는 칸을 가진 런타임 값 (컴포넌트, 키 컴포넌트의 줄, spec-gaps G186).
    /// </summary>
    public interface IRuntimeSlots
    {
        /// <summary>칸의 지금 값. <c>int</c>·<c>fixed</c>인 <c>field</c>가 아니면 <see cref="ScriptRuntimeException"/>을 던진다.</summary>
        Value ReadSlot(string name);

        /// <summary>보고서에 적을 칸의 이름 (<c>e3.Treasury.gold</c>).</summary>
        string SlotName(string name);
    }

    /// <summary><c>x[key]</c>를 받는 런타임 값 (키 컴포넌트의 줄 등).</summary>
    public interface IRuntimeIndexable
    {
        Value GetItem(Value key);
    }

    /// <summary><c>for x in value</c>로 돌 수 있는 런타임 값 (키 컴포넌트의 키들 등). 시작 시점의 목록을 돌려준다.</summary>
    public interface IRuntimeIterable
    {
        IReadOnlyList<Value> Iterate();
    }

    /// <summary>
    /// 크기와 키 포함을 아는 런타임 묶음 (키 컴포넌트의 줄 묶음). 파이썬 <c>dict</c>처럼 <c>len</c>, <c>in</c>(키가 있는가),
    /// 참/거짓(비면 거짓)을 받는다 (spec-gaps G104).
    /// </summary>
    public interface IRuntimeCollection : IRuntimeIterable
    {
        int Size();

        bool ContainsKey(Value key);
    }

    /// <summary>
    /// 반복 도중 사라진 항목을 아는 묶음 (spec-gaps G88·G194): 엔진이 준 엔티티 묶음과 키 줄 묶음. <c>for</c>는 시작 시점의 목록을 돌며
    /// 한 바퀴마다 이것으로 물어 죽은 엔티티와 뗀 줄을 건너뛴다. 스크립트가 만든 리스트는 파이썬 그대로다.
    /// </summary>
    public interface IRuntimeLiveCollection : IRuntimeCollection
    {
        bool IsGone(Value item);
    }

    /// <summary>판 크기를 따르는 묶음 (엔티티 묶음): 받을 때 든 수만큼 단계를 센다 (G467). 세는 데 원소를 훑지 않는다.</summary>
    public interface IRuntimeSized
    {
        int Held { get; }
    }

    /// <summary>
    /// 다른 값을 담은 런타임 값 (컴포넌트 값 <c>Wounded(turns=...)</c>). 이어서 실행할 프레임 사본을 만들 때 안에 든 람다도
    /// 사본의 것으로 바꿔야 해서(G143) 담은 값을 바꾼 새 값을 만든다.
    /// </summary>
    public interface IValueContainer
    {
        Value MapValues(Func<Value, Value> map);
    }

    /// <summary>값 동등 비교를 스스로 정하는 값 (엔티티 id 등). 그 밖의 값은 참조 동등이다.</summary>
    public interface IValueEquality
    {
        bool ValueEquals(Value other);
    }

    /// <summary><c>range(...)</c>의 결과. 원소를 만들어 두지 않고 반복할 때 센다.</summary>
    public sealed class RangeValue : Value, IValueEquality
    {
        /// <summary>파이썬처럼 같은 원소를 같은 순서로 내면 같다 (G142): <c>range(0) == range(5, 5)</c>.</summary>
        public bool ValueEquals(Value other)
        {
            if (!(other is RangeValue r) || r.Count != Count) return false;
            if (Count == 0) return true;
            return Start == r.Start && (Count == 1 || Step == r.Step);
        }

        public RangeValue(long start, long step, long count)
        {
            Start = start;
            Step = step;
            Count = count;
        }

        public long Start { get; }
        public long Step { get; }
        public long Count { get; }

        // 원소는 늘 long 안에 있으므로 중간값이 넘쳐도 감싸는 산술의 끝값이 맞다
        public long At(long index) => unchecked(Start + index * Step);

        public override string KindName => "range";
    }

    /// <summary>
    /// 함수 본문 안에서 만든 람다: 만든 함수의 지역 변수를 함께 들고 있고 부를 때 읽는다 (파이썬처럼 늦게 묶임).
    /// </summary>
    public sealed class ClosureValue : Value
    {
        internal ClosureValue(FunctionValue function, LocalTable captured)
        {
            Function = function;
            Captured = captured;
            captured.Captured = true;
        }

        public FunctionValue Function { get; }

        /// <summary>
        /// 만든 이름 공간의 지역 변수 표 (그 객체 자체). 칸 배치에 든 이름은 아직 값이 없어도 람다 안에서 전역 대신 이 이름을 본다 (G104).
        /// </summary>
        internal LocalTable Captured { get; }

        public override string KindName => "function";
    }

    /// <summary>실행기가 부르는 내장 함수. 인자는 위치 인자뿐이다.</summary>
    public sealed class PureBuiltin : Value
    {
        public PureBuiltin(string name, Func<IReadOnlyList<Value>, Value> body)
        {
            Name = name;
            Body = body;
        }

        /// <summary>키워드 인자도 받는 내장 (<c>text("키", n=3)</c>).</summary>
        public PureBuiltin(string name, Func<IReadOnlyList<Value>, IReadOnlyDictionary<string, Value>, Value> body)
        {
            Name = name;
            KeywordBody = body;
            Body = positional => body(positional, new SortedDictionary<string, Value>(StringComparer.Ordinal));
        }

        public string Name { get; }
        public Func<IReadOnlyList<Value>, Value> Body { get; }

        /// <summary>키워드 인자를 받으면 있다. 없으면 키워드 인자는 오류다.</summary>
        public Func<IReadOnlyList<Value>, IReadOnlyDictionary<string, Value>, Value>? KeywordBody { get; }

        /// <summary>
        /// 월드를 바꾸는 내장인가 (<c>spawn</c> 등, spec-gaps G134). 쓰기 모드 프레임의 문장(또는 이름 대입의 오른쪽 전체)으로만 부를 수 있다 (G117·G135).
        /// </summary>
        public bool Writes { get; set; }

        /// <summary>
        /// 난수를 뽑는 내장인가 (<c>random.randint</c> 등, spec-gaps G178). 식 안에서도 부를 수 있지만 Flow 본문(커맨드·핸들러·반응)과
        /// 그 본문이 부른 함수에서만이다. <c>derived</c>·조건·사전 조건에서 굴리면 읽기만 해도 값이 바뀐다.
        /// </summary>
        public bool Random { get; set; }

        /// <summary>
        /// UI 로컬 효과를 내는 내장인가 (<c>submit</c>, spec-gaps G278·G282). UI 쓰기 모드 프레임의 문장으로만 부를 수 있다.
        /// </summary>
        public bool WritesUi { get; set; }

        /// <summary>
        /// 실행을 멈추고 답을 기다리는 내장인가 (<c>ask</c>, spec S2·X1). 자리 규칙은 쓰는 내장과 같아서 <see cref="Writes"/>도 참이다
        /// (spec-gaps G136). 몸체가 돌려주는 값은 결과가 아니라 질문의 내용이고, 실행기는 그것을 들고 멈춘다.
        /// </summary>
        public bool Suspends { get; set; }

        /// <summary>
        /// 이 멈춤을 즉시 핸들러 안에서 쓸 수 없으면 그 이유, 쓸 수 있으면 null (spec-gaps G310). 몸체가 돌려준 질문 내용을 받는다.
        /// </summary>
        public Func<Value, string?>? RefusedInImmediate { get; set; }

        /// <summary>
        /// <c>emit</c>: 문장 실행 뒤 그 자리에서 부를 즉시 핸들러 (spec-gaps G310). 신호 값을 받아 도는 순서대로 준다.
        /// </summary>
        public Func<Value, IReadOnlyList<FunctionValue>>? Immediate { get; set; }

        /// <summary>즉시 핸들러 하나의 인자 (신호 값, 핸들러). null이면 그 핸들러는 돌지 않는다(받는 엔티티가 사라졌다, G151).</summary>
        public Func<Value, FunctionValue, IReadOnlyDictionary<string, Value>?>? ImmediateArguments { get; set; }

        /// <summary>
        /// 부른 함수의 모드 id도 받는 몸체 (<c>ask</c>가 커맨드 이름 <c>"React"</c>를 그 모드의 커맨드로 푼다). 있으면 이것을 부른다.
        /// </summary>
        public Func<string, IReadOnlyList<Value>, IReadOnlyDictionary<string, Value>, Value>? CallerBody { get; set; }

        /// <summary>오류 메시지의 이름. 없으면 "built-in function"이다 (컴포넌트·신호 생성자는 "component constructor Health", G230).</summary>
        public string? Kind { get; set; }

        public override string KindName => Kind ?? "built-in function";
    }

    /// <summary>
    /// 화면에 나갈 메시지: 텍스트 키와 이름 있는 인자 (<c>text("msg.walls_full", walls=3)</c>, spec S2 텍스트 키 타입·X4 P1,
    /// spec-gaps G113). 번역은 하지 않는다: 키와 인자만 들고 다니고 화면이 번역한다.
    /// </summary>
    public sealed class TextValue : Value, IValueEquality
    {
        /// <summary>같은 키에 같은 인자들이면 같다 (G142).</summary>
        public bool ValueEquals(Value other)
        {
            if (!(other is TextValue t) || t.Key != Key || t.Args.Count != Args.Count) return false;
            foreach (var pair in Args)
                if (!t.Args.TryGetValue(pair.Key, out var v) || !PureOps.ValuesEqual(pair.Value, v)) return false;
            return true;
        }

        public TextValue(string key, IReadOnlyDictionary<string, Value> args, IReadOnlyDictionary<string, string>? entityDefs = null)
        {
            Key = key;
            Args = args;
            EntityDefs = entityDefs ?? NoDefs;
        }

        private static readonly IReadOnlyDictionary<string, string> NoDefs = new SortedDictionary<string, string>(StringComparer.Ordinal);

        public string Key { get; }

        /// <summary>인자 (이름 서수 순).</summary>
        public IReadOnlyDictionary<string, Value> Args { get; }

        /// <summary>
        /// 엔티티 인자의 Def id, 인자 이름으로 (spec-gaps G267). <c>text()</c>를 부를 때 적어 두어 엔티티가 없어진 뒤에도 번역이 이름을 보인다.
        /// 그때 이미 없던 엔티티와 화면에서 가려진 엔티티는 빠진다. 엔티티는 Def가 바뀌지 않으므로 같음(<see cref="ValueEquals"/>)에는 넣지 않는다.
        /// </summary>
        public IReadOnlyDictionary<string, string> EntityDefs { get; }

        public override string KindName => "text";
    }

    /// <summary>
    /// 질문의 선택지 하나 (spec-gaps G271·G448): 고를 값과 보일 글. <c>option(값, label=, desc=, data=)</c>으로 만들고,
    /// <c>ask</c>는 맨 값을 감싸 질문의 선택지를 늘 이 모양으로 둔다. 커널은 값만 읽고 나머지는 화면이 읽는다.
    /// </summary>
    public sealed class OptionValue : Value, IValueEquality
    {
        public OptionValue(Value value, Value? label = null, Value? desc = null, Value? data = null)
        {
            Value = value;
            Label = label;
            Desc = desc;
            Data = data;
        }

        /// <summary>고르면 <c>r.choice</c>가 되는 값.</summary>
        public Value Value { get; }

        /// <summary>보일 이름: 텍스트 키(<see cref="StrValue"/>)나 <see cref="TextValue"/>. 없으면 null (화면이 값에서 꺼낸다, G270).</summary>
        public Value? Label { get; }

        /// <summary>보일 설명. <see cref="Label"/>과 같은 모양이다.</summary>
        public Value? Desc { get; }

        /// <summary>화면이 읽을 자유 데이터 (<see cref="DictValue"/>, 모양의 이름표도 여기에). 없으면 null.</summary>
        public Value? Data { get; }

        /// <summary>값만 있고 꾸밈이 없다 (맨 값을 감싼 것과 같다).</summary>
        public bool IsPlain => Label == null && Desc == null && Data == null;

        /// <summary>값과 꾸밈이 모두 같으면 같다 (G142).</summary>
        public bool ValueEquals(Value other) =>
            other is OptionValue o && PureOps.ValuesEqual(o.Value, Value) &&
            Same(o.Label, Label) && Same(o.Desc, Desc) && Same(o.Data, Data);

        private static bool Same(Value? a, Value? b) => a == null ? b == null : b != null && PureOps.ValuesEqual(a, b);

        public override string KindName => "option";
    }

    /// <summary>
    /// <c>look(이름, 키=값…)</c>의 값 (G388·G389). 이름은 호스트 그래픽 파일의 정의를 고르고, 키=값의 뜻은 커널이 모른다.
    /// 화면으로만 나가며 저장하거나 칸에 담을 수 없다.
    /// </summary>
    public sealed class LookValue : Value, IValueEquality
    {
        public LookValue(string name, SortedDictionary<string, Value> keys)
        {
            Name = name;
            Keys = keys;
        }

        public string Name { get; }

        /// <summary>키 순으로 정렬된 키=값. 값은 저장할 수 있는 평범한 값이다.</summary>
        public IReadOnlyDictionary<string, Value> Keys { get; }

        public bool ValueEquals(Value other)
        {
            if (!(other is LookValue o) || o.Name != Name || o.Keys.Count != Keys.Count) return false;
            foreach (var pair in Keys)
                if (!o.Keys.TryGetValue(pair.Key, out var v) || !PureOps.ValuesEqual(v, pair.Value)) return false;
            return true;
        }

        public override string KindName => "look";
    }

    public enum WhereKind
    {
        /// <summary>호스트의 이름 붙은 공간의 한 자리 (<c>at</c>).</summary>
        At,

        /// <summary>그 엔티티의 물체에 붙음 (<c>onto</c>).</summary>
        Onto,

        /// <summary>두 자리 사이 (<c>between</c>).</summary>
        Between,
    }

    /// <summary>
    /// 자리 값 <c>at(공간, 값)</c>·<c>onto(엔티티, 붙는 곳)</c>·<c>between(자리, 자리)</c> (G394·G406). 공간과 붙는 곳의 뜻은 호스트가 정한다.
    /// 화면으로만 나가며 저장하거나 칸에 담을 수 없다.
    /// </summary>
    public sealed class WhereValue : Value, IValueEquality
    {
        private WhereValue(WhereKind kind, string? name, Value? target, WhereValue? first, WhereValue? second)
        {
            Kind = kind;
            Name = name;
            Target = target;
            First = first;
            Second = second;
        }

        public static WhereValue At(string? space, Value value) => new WhereValue(WhereKind.At, space, value, null, null);

        public static WhereValue Onto(Value entity, string? point) => new WhereValue(WhereKind.Onto, point, entity, null, null);

        public static WhereValue Between(WhereValue first, WhereValue second) => new WhereValue(WhereKind.Between, null, null, first, second);

        public WhereKind Kind { get; }

        /// <summary>At의 공간 이름(null이면 기본 공간), Onto의 붙는 곳(null이면 물체 자체).</summary>
        public string? Name { get; }

        /// <summary>At의 자리 값, Onto의 엔티티.</summary>
        public Value? Target { get; }

        public WhereValue? First { get; }
        public WhereValue? Second { get; }

        public bool ValueEquals(Value other) =>
            other is WhereValue o && o.Kind == Kind && o.Name == Name && Same(o.Target, Target) && Same(o.First, First) &&
            Same(o.Second, Second);

        private static bool Same(Value? a, Value? b) => a == null ? b == null : b != null && PureOps.ValuesEqual(a, b);

        public override string KindName => "location";
    }

    /// <summary>
    /// <c>@world_marks</c>가 돌려주는 표시 하나 <c>mark(그림, at=자리, click=[동작, 인자], key=열쇠)</c> (G395·G396). 화면으로만 나간다.
    /// </summary>
    public sealed class MarkValue : Value, IValueEquality
    {
        public MarkValue(LookValue look, WhereValue where, string? action, IReadOnlyDictionary<string, Value>? arguments, Value? key,
            IReadOnlyDictionary<string, MarkInput>? inputs = null)
        {
            Inputs = inputs ?? new SortedDictionary<string, MarkInput>(StringComparer.Ordinal);
            Look = look;
            Where = where;
            Action = action;
            Arguments = arguments;
            Key = key;
        }

        public LookValue Look { get; }
        public WhereValue Where { get; }

        /// <summary>누르면 부를 <c>@ui_action</c> id. null이면 보이기만 한다.</summary>
        public string? Action { get; }

        /// <summary>그 동작의 인자 (이름 순). <see cref="Action"/>이 있으면 비어 있어도 있다.</summary>
        public IReadOnlyDictionary<string, Value>? Arguments { get; }

        /// <summary><c>key=</c>로 적은 열쇠. null이면 그림 이름과 자리가 열쇠다(G396).</summary>
        public Value? Key { get; }

        /// <summary><c>inputs=</c>: 입력 이름마다 부를 동작 (G418, 이름 순). <c>click=</c>은 <see cref="Action"/>에 따로 있다.</summary>
        public IReadOnlyDictionary<string, MarkInput> Inputs { get; }

        public bool ValueEquals(Value other)
        {
            if (!(other is MarkValue o) || !PureOps.ValuesEqual(o.Look, Look) || !PureOps.ValuesEqual(o.Where, Where) || o.Action != Action)
                return false;
            if ((o.Key == null) != (Key == null) || Key != null && !PureOps.ValuesEqual(o.Key!, Key)) return false;
            if (o.Inputs.Count != Inputs.Count) return false;
            foreach (var pair in Inputs)
                if (!o.Inputs.TryGetValue(pair.Key, out var input) || input.Action != pair.Value.Action ||
                    !MarkInput.SameArguments(input.Arguments, pair.Value.Arguments))
                    return false;
            if (Arguments == null || o.Arguments == null) return Arguments == o.Arguments;
            return MarkInput.SameArguments(o.Arguments, Arguments);
        }

        public override string KindName => "mark";
    }

    /// <summary><c>@world_fx</c>가 돌려주는 효과 하나 <c>fx(그림, at=자리)</c> (G398). 화면으로만 나간다.</summary>
    public sealed class FxValue : Value, IValueEquality
    {
        public FxValue(LookValue look, WhereValue where)
        {
            Look = look;
            Where = where;
        }

        public LookValue Look { get; }
        public WhereValue Where { get; }

        public bool ValueEquals(Value other) =>
            other is FxValue o && PureOps.ValuesEqual(o.Look, Look) && PureOps.ValuesEqual(o.Where, Where);

        public override string KindName => "fx";
    }

    /// <summary>표시가 한 입력에 부를 화면 동작과 인자 (G418).</summary>
    public sealed class MarkInput
    {
        public MarkInput(string action, IReadOnlyDictionary<string, Value> arguments)
        {
            Action = action;
            Arguments = arguments;
        }

        public string Action { get; }

        /// <summary>이름 순.</summary>
        public IReadOnlyDictionary<string, Value> Arguments { get; }

        internal static bool SameArguments(IReadOnlyDictionary<string, Value> a, IReadOnlyDictionary<string, Value> b)
        {
            if (a.Count != b.Count) return false;
            foreach (var pair in a)
                if (!b.TryGetValue(pair.Key, out var v) || !PureOps.ValuesEqual(v, pair.Value)) return false;
            return true;
        }
    }
}
