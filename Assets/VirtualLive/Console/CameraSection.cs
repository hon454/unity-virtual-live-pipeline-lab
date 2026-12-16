using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using VirtualLive.Stage;

namespace VirtualLive.Console
{
    /// <summary>
    /// Camera cuts: one button per shot (<see cref="StageShot"/>) and keys 1, 2, 3 (top row or
    /// numpad) through <see cref="StageCameraDirector.Cut"/>. The live shot's button is
    /// highlighted, also when something else cut. Buttons are disabled until the stage is ready.
    /// </summary>
    public sealed class CameraSection : ConsoleSection
    {
        public const string LiveClass = "vl-button--live";

        /// <summary>Shots in button and key order: key 1 is the first.</summary>
        public static readonly StageShot[] Shots = { StageShot.Wide, StageShot.TwoShot, StageShot.LowAngle };

        static readonly Key[] TopRowKeys = { Key.Digit1, Key.Digit2, Key.Digit3 };
        static readonly Key[] NumpadKeys = { Key.Numpad1, Key.Numpad2, Key.Numpad3 };

        readonly Button[] _buttons = new Button[Shots.Length];
        StageCameraDirector _shownDirector;
        int _shownLive = -2;

        public override string Title => "카메라";

        /// <summary>The button of <paramref name="shot"/> (for tests).</summary>
        public Button ButtonOf(StageShot shot)
        {
            var index = IndexOf(shot);
            return index >= 0 ? _buttons[index] : null;
        }

        // Array.IndexOf는 열거형을 비교자로 넘겨 할당할 수 있어 직접 찾는다.
        static int IndexOf(StageShot shot)
        {
            for (var i = 0; i < Shots.Length; i++)
                if (Shots[i] == shot) return i;
            return -1;
        }

        protected override void Build(VisualElement body)
        {
            var row = AddButtonRow(body);
            for (var i = 0; i < Shots.Length; i++)
            {
                var shot = Shots[i];
                var button = AddButton(row, $"{i + 1}  {shot}", () => Cut(shot));
                button.name = "shot-" + shot;
                button.SetEnabled(false);
                _buttons[i] = button;
            }
            AddCaption(body, "키보드 1 · 2 · 3으로도 바꾼다");
            Refresh();
        }

        /// <summary>Cuts to <paramref name="shot"/>. False (no exception) when the stage is not ready.</summary>
        public bool Cut(StageShot shot)
        {
            var director = Director;
            if (director == null) return false;
            var cut = director.Cut(shot);
            Refresh();
            return cut;
        }

        StageCameraDirector Director
        {
            get
            {
                var stage = Console != null ? Console.Stage : null;
                return stage != null && stage.Status == StageStatus.Ready ? stage.Director : null;
            }
        }

        public override void HandleKeys(Keyboard keyboard)
        {
            if (keyboard == null) return;
            for (var i = 0; i < Shots.Length; i++)
            {
                if (keyboard[TopRowKeys[i]].wasPressedThisFrame || keyboard[NumpadKeys[i]].wasPressedThisFrame)
                {
                    Cut(Shots[i]);
                    return;
                }
            }
        }

        public override void Refresh()
        {
            if (_buttons[0] == null) return;
            var director = Director;
            if (director != _shownDirector)
            {
                // 무대를 다시 만들면 디렉터가 바뀐다. 그 무대에 있는 구도만 누를 수 있다.
                for (var i = 0; i < Shots.Length; i++)
                    _buttons[i].SetEnabled(director != null && director.HasShot(Shots[i]));
                _shownDirector = director;
                _shownLive = -2;
            }
            var live = director != null ? IndexOf(director.CurrentShot) : -1;
            if (live == _shownLive) return;
            for (var i = 0; i < Shots.Length; i++)
                _buttons[i].EnableInClassList(LiveClass, i == live);
            _shownLive = live;
        }
    }
}
