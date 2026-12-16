using System.Globalization;
using UnityEngine;
using UnityEngine.UIElements;
using VirtualLive.Input;
using VirtualLive.Output;
using VirtualLive.Stage;

namespace VirtualLive.Console
{
    /// <summary>
    /// Cleanup and correction switches and the latency (#93). Three buttons turn
    /// <see cref="StageBootstrap.CleanMotion"/> (메우기), <see cref="StageBootstrap.SmoothMotion"/>
    /// (떨림 필터) and <see cref="StageBootstrap.LockFeet"/> (발 고정) on and off during Play; a button
    /// that is on is highlighted. Every switch blends, so none pops (ARCHITECTURE.md "클린업",
    /// "리타기팅"). The filter lives inside cleanup, so its button is disabled while cleanup is off.
    /// <para>
    /// The latency rows show the same numbers as the latency overlay: the average and maximum of
    /// t4 − t1 over <see cref="StageOutput.Latency"/>'s window, refreshed every
    /// <see cref="LatencyOverlay.RefreshInterval"/>, "—" when the window is empty or there is no
    /// <see cref="StageOutput"/> on the stage (definition: Docs/Guides/measurement.md "지연 표시").
    /// </para>
    /// </summary>
    public sealed class CleanupSection : ConsoleSection
    {
        public const string OnClass = CameraSection.LiveClass;
        public const string NoValue = LatencyOverlay.NoValue;

        /// <summary>Milliseconds the precomputed latency texts cover, in tenths; longer shows <see cref="OverRange"/>.</summary>
        public const int MaxTenths = 9999;
        public static readonly string OverRange = "≥ 1000 ms";

        // 0.0 ms부터 999.9 ms까지 0.1 ms마다 지연 표시와 같은 글(LatencyOverlay.FormatMilliseconds). 처음 칸을 만들 때 한 번.
        static string[] s_milliseconds;

        Button _clean;
        Button _smooth;
        Button _feet;
        Label _average;
        Label _max;

        int _shownClean = -1;
        int _shownSmooth = -1;
        int _shownEnabled = -1;
        int _shownFeet = -1;
        int _shownAverage = -2; // -1 = 값 없음
        int _shownMax = -2;
        float _nextLatency;
        StageOutput _output;
        StageBootstrap _outputOf;

        public override string Title => "클린업 · 보정";

        public Button CleanButton => _clean;
        public Button SmoothButton => _smooth;
        public Button FeetButton => _feet;

        /// <summary>The latency average and maximum shown now (for tests).</summary>
        public string AverageText => _average?.text;
        public string MaxText => _max?.text;

        /// <summary>The text shown for <paramref name="seconds"/> of latency, as the overlay shows it.</summary>
        public static string TextOf(double seconds) => TextOfTenths(TenthsOf(seconds));

        protected override void Build(VisualElement body)
        {
            if (s_milliseconds == null)
            {
                var texts = new string[MaxTenths + 1];
                for (var i = 0; i <= MaxTenths; i++) texts[i] = LatencyOverlay.FormatMilliseconds(i / 10000.0);
                s_milliseconds = texts;
            }

            var row = AddButtonRow(body);
            _clean = AddButton(row, "메우기", () => Toggle(Switch.Clean));
            _clean.name = "clean-motion";
            _smooth = AddButton(row, "떨림 필터", () => Toggle(Switch.Smooth));
            _smooth.name = "smooth-motion";
            _feet = AddButton(row, "발 고정", () => Toggle(Switch.Feet));
            _feet.name = "lock-feet";
            AddCaption(body, "켜진 것을 강조 · 0.3초에 걸쳐 섞는다");

            _average = AddRow(body, "지연 평균", NoValue);
            _max = AddRow(body, "지연 최대", NoValue);
            AddCaption(body, "t1→t4 · 최근 " +
                LatencyWindow.DefaultWindowSeconds.ToString("0.#", CultureInfo.InvariantCulture) + "초 · 지연 표시와 같은 값");
            Refresh();
        }

        enum Switch { Clean, Smooth, Feet }

        void Toggle(Switch which)
        {
            var stage = Console != null ? Console.Stage : null;
            if (stage == null) return;
            switch (which)
            {
                case Switch.Clean: stage.CleanMotion = !stage.CleanMotion; break;
                case Switch.Smooth: stage.SmoothMotion = !stage.SmoothMotion; break;
                case Switch.Feet: stage.LockFeet = !stage.LockFeet; break;
            }
            Refresh();
        }

        /// <summary>Turns cleanup (fill) on or off, as the button does.</summary>
        public void SetClean(bool on) => Set(Switch.Clean, on);

        /// <summary>Turns the jitter filter on or off, as the button does.</summary>
        public void SetSmooth(bool on) => Set(Switch.Smooth, on);

        /// <summary>Turns foot locking on or off, as the button does.</summary>
        public void SetFeet(bool on) => Set(Switch.Feet, on);

        void Set(Switch which, bool on)
        {
            var stage = Console != null ? Console.Stage : null;
            if (stage == null) return;
            var now = which == Switch.Clean ? stage.CleanMotion : which == Switch.Smooth ? stage.SmoothMotion : stage.LockFeet;
            if (now != on) Toggle(which);
        }

        public override void Refresh()
        {
            if (_clean == null) return;
            var stage = Console != null ? Console.Stage : null;
            var has = stage != null;
            Show(_clean, has && stage.CleanMotion, ref _shownClean);
            Show(_smooth, has && stage.SmoothMotion, ref _shownSmooth);
            Show(_feet, has && stage.LockFeet, ref _shownFeet);
            // 무대가 없으면 다 꺼진다. 떨림 필터는 클린업 안에 있어 클린업이 꺼지면 누를 수 없다(값은 남는다).
            var enabled = (has ? 1 : 0) | (has && stage.CleanMotion ? 2 : 0);
            if (enabled != _shownEnabled)
            {
                _clean.SetEnabled(has);
                _feet.SetEnabled(has);
                _smooth.SetEnabled(has && stage.CleanMotion);
                _shownEnabled = enabled;
            }
            RefreshLatency(stage);
        }

        static void Show(Button button, bool on, ref int shown)
        {
            var state = on ? 1 : 0;
            if (state == shown) return;
            button.EnableInClassList(OnClass, on);
            shown = state;
        }

        void RefreshLatency(StageBootstrap stage)
        {
            if (Time.unscaledTime < _nextLatency && _shownAverage != -2) return;
            _nextLatency = Time.unscaledTime + LatencyOverlay.RefreshInterval;

            if (stage != _outputOf || (_output == null && stage != null))
            {
                // 송출은 무대와 같은 GameObject에 붙는다. 무대가 바뀌거나 아직 없을 때만 찾는다(할당 없음).
                _output = null;
                if (stage != null) stage.TryGetComponent(out _output);
                _outputOf = stage;
            }
            int average = -1, max = -1;
            if (_output != null && _output.Latency.TryGetStats(MotionClock.Seconds, out var a, out var m, out _))
            {
                average = TenthsOf(a);
                max = TenthsOf(m);
            }
            if (average != _shownAverage)
            {
                _average.text = TextOfTenths(average);
                _shownAverage = average;
            }
            if (max != _shownMax)
            {
                _max.text = TextOfTenths(max);
                _shownMax = max;
            }
        }

        // 지연(초)을 0.1 ms 단위 정수로. 지연 표시의 "0.0" 반올림과 같다. 넘치면 MaxTenths + 1.
        static int TenthsOf(double seconds)
        {
            var tenths = System.Math.Round(seconds * 10000.0, System.MidpointRounding.AwayFromZero);
            if (double.IsNaN(tenths) || tenths < 0) return -1;
            return tenths > MaxTenths ? MaxTenths + 1 : (int)tenths;
        }

        static string TextOfTenths(int tenths)
        {
            if (tenths < 0 || s_milliseconds == null) return NoValue;
            return tenths > MaxTenths ? OverRange : s_milliseconds[tenths];
        }
    }
}
