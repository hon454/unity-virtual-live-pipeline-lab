using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace VirtualLive.Console
{
    /// <summary>
    /// The step guide band at the top of the console (#220): the step to do now and the time left,
    /// then the next step and the seconds until it. Two lines, because the console already fills
    /// most of a 1080p screen (ARCHITECTURE.md "운영자 콘솔"). Hidden until
    /// <see cref="Begin"/>; <c>run_demo.py --guide</c> calls it once through
    /// <c>unity command script eval</c> with the steps and the wall-clock start, and the section
    /// then counts on its own clock every frame. It drives nothing: it only shows the script.
    /// <para>
    /// Like the rest of the console it is screen UI, so it is on the Unity window and not in the
    /// Syphon feed. Every text is made in <see cref="Begin"/>; <see cref="Refresh"/> only picks
    /// them (invariant 5). A step change logs one "[Guide] step" line with the wall-clock time.
    /// </para>
    /// </summary>
    public sealed class GuideSection : ConsoleSection
    {
        public const string GuideClass = "vl-guide";
        public const string NowClass = "vl-guide-now";
        public const string SoonClass = "vl-guide--soon";
        public const string RemainingClass = "vl-guide-remaining";
        public const string NextClass = "vl-guide-next";
        public const string NextTextClass = "vl-guide-next-text";
        public const string BeforeText = "곧 시작";
        public const string DoneText = "안내 끝";
        public const string LogPrefix = "[Guide] ";
        /// <summary>The next step is highlighted when it is this many seconds away or less.</summary>
        public const int SoonSeconds = 3;

        static readonly long UnixEpochTicks = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

        Label _remaining;
        Label _now;
        Label _nextIn;
        Label _next;
        VisualElement _nextRow;

        float[] _starts;
        float _length;
        double _startUnix;
        string[] _nowTexts;
        string[] _nextTexts;
        string[] _logTexts;
        string[] _seconds; // "남은 n초"
        string[] _secondsUntil; // "n초 뒤"

        int _shownStep = int.MinValue; // -1 시작 전, 0..n-1 단계, n 끝
        int _shownRemaining = -1;
        int _shownNextIn = -1;
        int _shownSoon = -1;

        public override string Title => "안내";

        /// <summary>Seconds since 1970-01-01 UTC. Tests replace it.</summary>
        public Func<double> Clock { get; set; } = UnixNow;

        public static double UnixNow() => (DateTime.UtcNow.Ticks - UnixEpochTicks) / (double)TimeSpan.TicksPerSecond;

        /// <summary>True once <see cref="Begin"/> accepted a script.</summary>
        public bool Active => _starts != null;

        /// <summary>The step shown now: -1 before the first, the step count after the last.</summary>
        public int ShownStep => _shownStep;

        public string RemainingText => _remaining?.text;
        public string NowText => _now?.text;
        public string NextText => _next?.text;
        public string NextInText => _nextIn?.text;
        public bool NextShown => _nextRow != null && _nextRow.style.display != DisplayStyle.None;

        // 콘솔은 이미 1080p 높이를 거의 채운다. 띠는 칸 제목 없이 두 줄로 둔다:
        // 지금 할 동작 | 남은 시간, 다음 동작 | 그때까지 남은 초.
        protected override void Build(VisualElement body)
        {
            body.AddToClassList(GuideClass);
            body.style.display = DisplayStyle.None;
            foreach (var child in body.Children())
                if (child.ClassListContains("vl-section-title")) child.style.display = DisplayStyle.None;

            var top = NewRow(body);
            _now = new Label();
            _now.AddToClassList(NowClass);
            top.Add(_now);
            _remaining = NewValue(top);
            _remaining.AddToClassList(RemainingClass);
            _nextRow = NewRow(body);
            _nextRow.AddToClassList(NextClass);
            _next = new Label();
            _next.AddToClassList("vl-key");
            _next.AddToClassList(NextTextClass);
            _nextRow.Add(_next);
            _nextIn = NewValue(_nextRow);
        }

        static VisualElement NewRow(VisualElement parent)
        {
            var row = new VisualElement();
            row.AddToClassList("vl-row");
            parent.Add(row);
            return row;
        }

        static Label NewValue(VisualElement row)
        {
            var value = new Label();
            value.AddToClassList("vl-value");
            row.Add(value);
            return value;
        }

        /// <summary>
        /// Shows a script: step start times in seconds (the first 0, increasing), what to do in each
        /// step, the script length, and the wall-clock start in Unix milliseconds. False (no
        /// exception) when the script is malformed.
        /// </summary>
        public bool Begin(float[] starts, string[] steps, float length, long startUnixMs)
        {
            if (!Valid(starts, steps, length, out var why))
            {
                Debug.LogWarning(LogPrefix + "script rejected: " + why);
                return false;
            }
            var n = starts.Length;
            _starts = (float[])starts.Clone();
            _length = length;
            _startUnix = startUnixMs / 1000.0;
            _nowTexts = new string[n];
            _nextTexts = new string[n];
            _logTexts = new string[n];
            for (var i = 0; i < n; i++)
            {
                _nowTexts[i] = $"{i + 1}/{n}  {steps[i]}";
                _nextTexts[i] = $"다음 · {steps[i]}";
                _logTexts[i] = $"{LogPrefix}step {i + 1}/{n} at {Seconds(starts[i])}s: {steps[i]}";
            }
            // 시작 전 기다림(리드)도 셀 수 있게 지금부터 끝까지의 초만큼 글을 만든다.
            var lead = Math.Max(0.0, _startUnix - Clock());
            var count = (int)Math.Ceiling(length + lead) + 2;
            _seconds = new string[count];
            _secondsUntil = new string[count];
            for (var i = 0; i < count; i++)
            {
                _seconds[i] = "남은 " + i + "초";
                _secondsUntil[i] = i + "초 뒤";
            }
            _shownStep = int.MinValue;
            _shownRemaining = _shownNextIn = _shownSoon = -1;
            if (Root != null) Root.style.display = DisplayStyle.Flex;
            Debug.Log($"{LogPrefix}started: {n} steps, {Seconds(length)}s, first step at " +
                      DateTimeOffset.FromUnixTimeMilliseconds(startUnixMs).ToLocalTime().ToString("HH:mm:ss.fff"));
            Refresh();
            return true;
        }

        static string Seconds(float value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

        static bool Valid(float[] starts, string[] steps, float length, out string why)
        {
            why = null;
            if (starts == null || steps == null || starts.Length == 0) why = "no steps";
            else if (steps.Length != starts.Length) why = "arrays differ in length";
            else if (starts[0] != 0f) why = "the first step must start at 0";
            else if (!(length > starts[starts.Length - 1]) || float.IsInfinity(length)) why = "the length must be after the last step";
            else
            {
                for (var i = 1; i < starts.Length; i++)
                    if (!(starts[i] > starts[i - 1])) { why = $"step {i + 1} does not start after step {i}"; break; }
                for (var i = 0; why == null && i < steps.Length; i++)
                    if (string.IsNullOrEmpty(steps[i])) why = $"step {i + 1} has no text";
            }
            return why == null;
        }

        public override void Refresh()
        {
            if (_starts == null) return;
            var t = Clock() - _startUnix;
            var n = _starts.Length;
            int step;
            if (t < 0) step = -1;
            else if (t >= _length) step = n;
            else
            {
                step = 0;
                while (step + 1 < n && t >= _starts[step + 1]) step++;
            }

            if (step != _shownStep)
            {
                _shownStep = step;
                if (step < 0)
                {
                    _now.text = BeforeText;
                }
                else if (step >= n)
                {
                    _now.text = DoneText;
                    Debug.Log(LogPrefix + "done at " + DateTime.Now.ToString("HH:mm:ss.fff"));
                }
                else
                {
                    _now.text = _nowTexts[step];
                    Debug.Log(_logTexts[step] + " · started " + DateTime.Now.ToString("HH:mm:ss.fff"));
                }
                var next = step + 1;
                var hasNext = next < n;
                _nextRow.style.display = hasNext ? DisplayStyle.Flex : DisplayStyle.None;
                if (hasNext) _next.text = _nextTexts[next];
                _shownNextIn = -1;
            }

            SetSeconds(_remaining, _seconds, Math.Min(_length, _length - t), ref _shownRemaining);
            if (step + 1 < n)
            {
                var until = _starts[step + 1] - t;
                SetSeconds(_nextIn, _secondsUntil, until, ref _shownNextIn);
                var soon = until <= SoonSeconds ? 1 : 0;
                if (soon != _shownSoon)
                {
                    _shownSoon = soon;
                    Root.EnableInClassList(SoonClass, soon == 1);
                }
            }
            else if (_shownSoon != 0)
            {
                _shownSoon = 0;
                Root.EnableInClassList(SoonClass, false);
            }
        }

        // 남은 초는 올림으로 보인다: 14.2초 남으면 "15초". 0 아래는 0, 만든 글보다 크면 마지막 글.
        static void SetSeconds(Label label, string[] texts, double seconds, ref int shown)
        {
            var whole = seconds <= 0 ? 0 : (int)Math.Ceiling(seconds);
            if (whole >= texts.Length) whole = texts.Length - 1;
            if (whole == shown) return;
            shown = whole;
            label.text = texts[whole];
        }
    }
}
