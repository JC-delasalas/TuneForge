using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;

namespace TuneForge.App
{
    /// <summary>
    /// A tick box or switch whose Click also happens when a screen reader, voice control or another assistive
    /// tool operates it. The standard one only flips its picture then, and the setting behind it stays as it was.
    /// Use it wherever Click does the work.
    /// </summary>
    public class PressCheckBox : CheckBox
    {
        protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }

        sealed class Peer : CheckBoxAutomationPeer, IToggleProvider
        {
            public Peer(PressCheckBox owner) : base(owner) { }

            ToggleState IToggleProvider.ToggleState
            {
                get { bool? on = ((PressCheckBox)Owner).IsChecked; return on == null ? ToggleState.Indeterminate : on.Value ? ToggleState.On : ToggleState.Off; }
            }

            void IToggleProvider.Toggle()
            {
                if (!IsEnabled()) throw new ElementNotEnabledException();
                ((PressCheckBox)Owner).OnClick();
            }
        }
    }

    /// <summary>The same for a choice in a row of chips.</summary>
    public class PressRadioButton : RadioButton
    {
        protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }

        sealed class Peer : RadioButtonAutomationPeer, ISelectionItemProvider
        {
            public Peer(PressRadioButton owner) : base(owner) { }

            bool ISelectionItemProvider.IsSelected { get { return ((PressRadioButton)Owner).IsChecked == true; } }
            IRawElementProviderSimple ISelectionItemProvider.SelectionContainer { get { return null; } }
            void ISelectionItemProvider.AddToSelection() { ((ISelectionItemProvider)this).Select(); }
            void ISelectionItemProvider.RemoveFromSelection() { if (((PressRadioButton)Owner).IsChecked == true) throw new System.InvalidOperationException(); }

            void ISelectionItemProvider.Select()
            {
                if (!IsEnabled()) throw new ElementNotEnabledException();
                ((PressRadioButton)Owner).OnClick();
            }
        }
    }
}
