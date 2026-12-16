using System;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace VirtualLive.Console
{
    /// <summary>
    /// One section of the <see cref="OperatorConsole"/>: a title and its rows and buttons, stacked
    /// under the previous section. A new console feature is one subclass added in
    /// <see cref="OperatorConsole"/>'s section list (ARCHITECTURE.md "운영자 콘솔").
    /// <para>
    /// <see cref="Build"/> runs once and may allocate. <see cref="Refresh"/> and
    /// <see cref="HandleKeys"/> run every frame: they must not allocate (set a label's text only
    /// when the value changed, from strings made in advance) and must not throw (invariant 5).
    /// </para>
    /// </summary>
    public abstract class ConsoleSection
    {
        public const string SectionClass = "vl-section";

        /// <summary>The section's element (title and body), once attached.</summary>
        public VisualElement Root { get; private set; }

        /// <summary>The console this section belongs to, once attached.</summary>
        protected OperatorConsole Console { get; private set; }

        /// <summary>Short title shown above the section.</summary>
        public abstract string Title { get; }

        internal void Attach(OperatorConsole console, VisualElement parent)
        {
            Console = console;
            Root = new VisualElement { name = GetType().Name };
            Root.AddToClassList(SectionClass);
            var title = new Label(Title);
            title.AddToClassList("vl-section-title");
            Root.Add(title);
            parent.Add(Root);
            Build(Root);
        }

        /// <summary>Creates the section's elements under <paramref name="body"/>. Runs once.</summary>
        protected abstract void Build(VisualElement body);

        /// <summary>Brings the shown values up to date. Every frame; no allocation.</summary>
        public virtual void Refresh() { }

        /// <summary>Reacts to this frame's key presses. Every frame; no allocation. Keyboard may be null.</summary>
        public virtual void HandleKeys(Keyboard keyboard) { }

        /// <summary>
        /// Releases what the section opened (a socket, say). The console calls it once when it is destroyed
        /// or drops the section after an exception; it must not throw.
        /// </summary>
        internal void Close() => OnClose();

        /// <summary>Override to release resources; see <see cref="Close"/>.</summary>
        protected virtual void OnClose() { }

        /// <summary>A key and value row; returns the value label.</summary>
        protected static Label AddRow(VisualElement parent, string key, string value = "")
        {
            var row = new VisualElement();
            row.AddToClassList("vl-row");
            row.AddToClassList("vl-row--spaced");
            var keyLabel = new Label(key);
            keyLabel.AddToClassList("vl-key");
            var valueLabel = new Label(value);
            valueLabel.AddToClassList("vl-value");
            row.Add(keyLabel);
            row.Add(valueLabel);
            parent.Add(row);
            return valueLabel;
        }

        /// <summary>A horizontal row that buttons share equally.</summary>
        protected static VisualElement AddButtonRow(VisualElement parent)
        {
            var row = new VisualElement();
            row.AddToClassList("vl-button-row");
            parent.Add(row);
            return row;
        }

        protected static Button AddButton(VisualElement parent, string text, Action onClick)
        {
            var button = new Button(onClick) { text = text };
            button.AddToClassList("vl-button");
            parent.Add(button);
            return button;
        }

        protected static Label AddCaption(VisualElement parent, string text)
        {
            var caption = new Label(text);
            caption.AddToClassList("vl-caption");
            parent.Add(caption);
            return caption;
        }
    }
}
