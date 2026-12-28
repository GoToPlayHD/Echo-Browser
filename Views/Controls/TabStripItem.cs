using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;

namespace EchoBrowser.Views.Controls
{
    /// <summary>Tab-Leiste, die Screenreadern als solche erscheint (Liste von Tabs mit genau einem ausgewählten).</summary>
    public sealed class TabStrip : ItemsControl
    {
        // Angesteuert werden die Tabs, nicht die Leiste selbst
        static TabStrip() => FocusableProperty.OverrideMetadata(typeof(TabStrip), new FrameworkPropertyMetadata(false));

        protected override AutomationPeer OnCreateAutomationPeer() => new TabStripPeer(this);

        /// <summary>Sichtbare Einträge in Reihenfolge – ohne Tabs eingeklappter Gruppen.</summary>
        internal IEnumerable<TabStripItem> VisibleItems =>
            Enumerable.Range(0, Items.Count).Select(ItemAt).OfType<TabStripItem>().Where(i => i.IsVisible);

        /// <summary>Oberfläche eines Eintrags; null, solange er noch nicht erzeugt ist.</summary>
        internal TabStripItem? ItemFor(object item) => ItemAt(Items.IndexOf(item));

        private TabStripItem? ItemAt(int index) =>
            index >= 0 && ItemContainerGenerator.ContainerFromIndex(index) is ContentPresenter { } container && VisualTreeHelper.GetChildrenCount(container) > 0
                ? VisualTreeHelper.GetChild(container, 0) as TabStripItem
                : null;
    }

    internal sealed class TabStripPeer : FrameworkElementAutomationPeer, ISelectionProvider
    {
        public TabStripPeer(TabStrip owner) : base(owner) { }

        protected override string GetClassNameCore() => nameof(TabStrip);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Tab;
        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.Selection ? this : base.GetPattern(patternInterface);

        public bool CanSelectMultiple => false;
        public bool IsSelectionRequired => true;

        public IRawElementProviderSimple[] GetSelection() =>
            ((TabStrip)Owner).VisibleItems.Where(i => i.IsSelected)
                .Select(i => ProviderFromPeer(CreatePeerForElement(i))).ToArray();
    }

    /// <summary>
    /// Eintrag der Tab-Leiste (Tab oder Gruppenkopf): lässt sich per Tastatur ansteuern und erscheint Screenreadern als
    /// Tab bzw. als Knopf zum Auf- und Zuklappen. Was ein Eintrag tut, entscheidet das Hauptfenster (MainWindow.TabKeyboard.cs).
    /// </summary>
    public sealed class TabStripItem : Border
    {
        static TabStripItem() =>
            FocusableProperty.OverrideMetadata(typeof(TabStripItem), new FrameworkPropertyMetadata(true));

        public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.Register(
            nameof(IsSelected), typeof(bool), typeof(TabStripItem), new PropertyMetadata(false, OnIsSelectedChanged));

        /// <summary>Der Tab ist aktiv.</summary>
        public bool IsSelected { get => (bool)GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }

        public static readonly DependencyProperty IsCollapsedProperty = DependencyProperty.Register(
            nameof(IsCollapsed), typeof(bool?), typeof(TabStripItem), new PropertyMetadata(null, OnIsCollapsedChanged));

        /// <summary>Gruppenkopf: eingeklappt? null = der Eintrag ist ein Tab.</summary>
        public bool? IsCollapsed { get => (bool?)GetValue(IsCollapsedProperty); set => SetValue(IsCollapsedProperty, value); }

        /// <summary>Eingabetaste, Leertaste oder Screenreader: Tab auswählen bzw. Gruppe auf- oder zuklappen.</summary>
        public event EventHandler? Invoked;

        internal void Invoke() => Invoked?.Invoke(this, EventArgs.Empty);

        protected override AutomationPeer OnCreateAutomationPeer() => new TabStripItemPeer(this);

        private static void OnIsSelectedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (UIElementAutomationPeer.FromElement((UIElement)d) is not { } peer) return;
            peer.RaisePropertyChangedEvent(SelectionItemPatternIdentifiers.IsSelectedProperty, e.OldValue, e.NewValue);
            if ((bool)e.NewValue) peer.RaiseAutomationEvent(AutomationEvents.SelectionItemPatternOnElementSelected);
        }

        private static void OnIsCollapsedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (UIElementAutomationPeer.FromElement((UIElement)d) is not { } peer || e.OldValue is not bool || e.NewValue is not bool) return;
            peer.RaisePropertyChangedEvent(ExpandCollapsePatternIdentifiers.ExpandCollapseStateProperty,
                TabStripItemPeer.StateOf((bool)e.OldValue), TabStripItemPeer.StateOf((bool)e.NewValue));
        }
    }

    internal sealed class TabStripItemPeer : FrameworkElementAutomationPeer, ISelectionItemProvider, IExpandCollapseProvider
    {
        public TabStripItemPeer(TabStripItem owner) : base(owner) { }

        private TabStripItem Item => (TabStripItem)Owner;
        private bool IsGroup => Item.IsCollapsed != null;

        internal static ExpandCollapseState StateOf(bool collapsed) => collapsed ? ExpandCollapseState.Collapsed : ExpandCollapseState.Expanded;

        protected override string GetClassNameCore() => nameof(TabStripItem);
        protected override AutomationControlType GetAutomationControlTypeCore() =>
            IsGroup ? AutomationControlType.Button : AutomationControlType.TabItem;
        // Die gerade nicht gezeigte Leiste (waagrecht oder senkrecht) hat dieselben Tabs – sie zählt nicht
        protected override bool IsControlElementCore() => Owner.IsVisible;
        protected override bool IsContentElementCore() => Owner.IsVisible;

        public override object? GetPattern(PatternInterface patternInterface) => patternInterface switch
        {
            PatternInterface.SelectionItem when !IsGroup => this,
            PatternInterface.ExpandCollapse when IsGroup => this,
            _ => base.GetPattern(patternInterface)
        };

        // »Tab 2 von 5«
        protected override int GetPositionInSetCore() =>
            Strip is { } strip && Item.TemplatedParent is DependencyObject container ? strip.ItemContainerGenerator.IndexFromContainer(container) + 1 : -1;
        protected override int GetSizeOfSetCore() => Strip?.Items.Count ?? -1;

        private TabStrip? Strip => Item.TemplatedParent is DependencyObject container ? ItemsControl.ItemsControlFromItemContainer(container) as TabStrip : null;

        public bool IsSelected => Item.IsSelected;
        public void Select() => InvokeLater();
        public void AddToSelection() => InvokeLater();
        public void RemoveFromSelection() { }
        public IRawElementProviderSimple? SelectionContainer =>
            Strip is { } strip ? ProviderFromPeer(CreatePeerForElement(strip)) : null;

        public ExpandCollapseState ExpandCollapseState => StateOf(Item.IsCollapsed == true);
        public void Expand() { if (Item.IsCollapsed == true) InvokeLater(); }
        public void Collapse() { if (Item.IsCollapsed == false) InvokeLater(); }

        // Der Screenreader wartet auf die Rückkehr des Aufrufs – die Aktion danach ausführen
        private void InvokeLater()
        {
            if (!IsEnabled()) throw new ElementNotEnabledException();
            Item.Dispatcher.BeginInvoke(Item.Invoke);
        }
    }
}
