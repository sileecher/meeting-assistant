using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;

namespace MeetingAssistant.Wpf.Presentation;

/// <summary>Navigation selection invokes the same command as a user click.</summary>
public sealed class NavigationRadioButton : RadioButton
{
    protected override AutomationPeer OnCreateAutomationPeer() => new NavigationPeer(this);
    internal void SelectFromAutomation() => OnClick();

    private sealed class NavigationPeer(NavigationRadioButton owner) : RadioButtonAutomationPeer(owner), ISelectionItemProvider
    {
        public override object GetPattern(PatternInterface patternInterface) =>
            patternInterface == PatternInterface.SelectionItem ? this : base.GetPattern(patternInterface);
        public bool IsSelected => owner.IsChecked == true;
        public IRawElementProviderSimple? SelectionContainer => null;
        public void Select()
        {
            if (!owner.IsEnabled) throw new System.Windows.Automation.ElementNotEnabledException();
            owner.SelectFromAutomation();
        }
        public void AddToSelection() => Select();
        public void RemoveFromSelection() => throw new InvalidOperationException("Navigation requires a selected page.");
    }
}
