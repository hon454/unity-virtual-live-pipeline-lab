using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;
using VirtualLive.Stage;

namespace VirtualLive.Console
{
    /// <summary>
    /// The operator console in the top-left corner of the Unity window (ARCHITECTURE.md
    /// "운영자 콘솔"). UI Toolkit with the same theme as the latency overlay
    /// (Resources/VirtualLiveUI/Theme.tss). Sits on the stage GameObject next to
    /// <see cref="StageBootstrap"/> and reads and drives the stage through it.
    /// <para>
    /// The console is screen UI drawn over the camera like the latency overlay, so it is on the
    /// Unity window and not in the Syphon feed, which sends the stage camera only.
    /// </para>
    /// <para>
    /// Sections stack top to bottom in the order of <see cref="CreateSections"/>. Each frame the
    /// console lets every section handle the keyboard, then refresh. Neither allocates or throws
    /// (invariant 5).
    /// </para>
    /// </summary>
    public sealed class OperatorConsole : MonoBehaviour
    {
        public const string ThemeResource = "VirtualLiveUI/Theme";
        public const string ConsoleClass = "vl-console";
        const int SortingOrder = 110; // 지연 표시(100) 위

        [Tooltip("비우면 같은 GameObject의 StageBootstrap")]
        [SerializeField] StageBootstrap stage;

        readonly List<ConsoleSection> _sections = new List<ConsoleSection>();
        UIDocument _document;
        PanelSettings _panelSettings;
        VisualElement _box;

        /// <summary>The stage the console shows and drives, or null.</summary>
        public StageBootstrap Stage
        {
            get
            {
                if (stage == null) TryGetComponent(out stage);
                return stage;
            }
            set => stage = value;
        }

        /// <summary>The console box (for tests and evidence renders).</summary>
        public VisualElement Box => _box;

        public PanelSettings PanelSettings => _panelSettings;

        public IReadOnlyList<ConsoleSection> Sections => _sections;

        /// <summary>The first section of type <typeparamref name="T"/>, or null.</summary>
        public T GetSection<T>() where T : ConsoleSection
        {
            foreach (var section in _sections)
                if (section is T match) return match;
            return null;
        }

        // 콘솔의 칸. 뒤 이슈는 칸 클래스 하나를 만들고 여기에 한 줄을 더한다.
        static IEnumerable<ConsoleSection> CreateSections()
        {
            yield return new GuideSection(); // 맨 위 띠. run_demo.py --guide가 켤 때만 보인다(#220)
            yield return new SourceSection();
            yield return new CameraSection();
            yield return new CleanupSection();
            yield return new FaultSection();
        }

        void Awake()
        {
            var theme = Resources.Load<ThemeStyleSheet>(ThemeResource);
            if (theme == null) Debug.LogWarning($"[Console] UI theme Resources/{ThemeResource} not found; the console is unstyled.");
            _panelSettings = ScriptableObject.CreateInstance<PanelSettings>();
            _panelSettings.name = "OperatorConsolePanel";
            _panelSettings.hideFlags = HideFlags.DontSave;
            _panelSettings.themeStyleSheet = theme;
            _panelSettings.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            _panelSettings.referenceResolution = new Vector2Int(1920, 1080);
            _panelSettings.screenMatchMode = PanelScreenMatchMode.MatchWidthOrHeight;
            _panelSettings.match = 1f; // 높이 기준: 1080p에서 USS의 px 그대로
            _panelSettings.sortingOrder = SortingOrder;

            // UIDocument는 자식 GameObject에 둔다. 무대 GameObject의 다른 컴포넌트와 섞이지 않게.
            var go = new GameObject("OperatorConsoleUI");
            go.SetActive(false);
            go.transform.SetParent(transform, false);
            _document = go.AddComponent<UIDocument>();
            _document.panelSettings = _panelSettings;
            go.SetActive(true);

            foreach (var section in CreateSections()) _sections.Add(section);
            EnsureTree();
        }

        void Update()
        {
            EnsureTree();
            Tick(Keyboard.current);
        }

        /// <summary>One frame of the console: keys, then values. Public for tests.</summary>
        public void Tick(Keyboard keyboard)
        {
            for (var i = 0; i < _sections.Count; i++)
            {
                var section = _sections[i];
                if (section.Root == null) continue;
                try
                {
                    section.HandleKeys(keyboard);
                    section.Refresh();
                }
                catch (System.Exception e)
                {
                    // 칸 하나의 버그가 콘솔과 무대를 멈추지 않게 한다(불변식 5). 같은 오류가 매 프레임 쌓이지 않도록 그 칸을 뺀다.
                    Debug.LogException(e);
                    section.Root.RemoveFromHierarchy();
                    _sections.RemoveAt(i--);
                    CloseSection(section);
                }
            }
        }

        /// <summary>
        /// Adds a section below the others. For a section that lives outside this assembly; the
        /// console's own sections are listed in <c>CreateSections</c>.
        /// </summary>
        public void AddSection(ConsoleSection section)
        {
            if (section == null || _sections.Contains(section)) return;
            _sections.Add(section);
            if (_box != null) section.Attach(this, _box);
        }

        // UIDocument는 켜질 때 루트를 새로 만든다. 루트에 상자가 없으면 다시 붙인다.
        void EnsureTree()
        {
            if (_document == null) return;
            var root = _document.rootVisualElement;
            if (root == null) return;
            if (_box != null && _box.parent == root) return;

            root.pickingMode = PickingMode.Ignore; // 콘솔 밖은 클릭을 막지 않는다
            _box = new VisualElement { name = "operator-console" };
            _box.AddToClassList("vl-panel");
            _box.AddToClassList(ConsoleClass);
            var title = new Label("운영자 콘솔");
            title.AddToClassList("vl-title");
            _box.Add(title);
            foreach (var section in _sections) section.Attach(this, _box);
            root.Add(_box);
        }

        static void CloseSection(ConsoleSection section)
        {
            try { section.Close(); }
            catch (System.Exception e) { Debug.LogException(e); }
        }

        void OnDestroy()
        {
            foreach (var section in _sections) CloseSection(section);
            if (_document != null) Destroy(_document.gameObject);
            if (_panelSettings != null) Destroy(_panelSettings);
        }
    }
}
