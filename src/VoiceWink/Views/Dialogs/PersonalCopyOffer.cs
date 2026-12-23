using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using VoiceWink.Helpers;

namespace VoiceWink.Views.Dialogs;

/// <summary>The offer, inside an edit form, to save to a personal copy of a built-in enhancement (PRM-11).</summary>
internal sealed class PersonalCopyOffer
{
    private readonly CheckBox _copy = new() { Content = "Save as a personal copy", IsChecked = true };
    private readonly CheckBox _takeOver = new()
    {
        Content = "Use the copy for the hotkey, trigger words and app modes",
        IsChecked = true,
        Margin = new Thickness(24, 0, 0, 0), // depends on the box above
    };

    private readonly TextBlock _note = AppDialog.Note("Updates change built-in enhancements only if you haven't edited them.");

    internal PersonalCopyOffer()
    {
        AutomationProperties.SetLiveSetting(_note, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(_note, $"{_copy.Content}. {_note.Text}");
        _copy.Checked += (_, _) => _takeOver.Visibility = Visibility.Visible;
        _copy.Unchecked += (_, _) => _takeOver.Visibility = Visibility.Collapsed;
        Panel = new StackPanel
        {
            Margin = new Thickness(0, 8, 0, 0),
            Children = { _copy, _takeOver, _note },
        };
    }

    internal StackPanel Panel { get; }

    /// <summary>Shows or hides the offer; Narrator reads it when it appears, because it is ticked.</summary>
    internal void Show(bool visible)
    {
        var appears = visible && Panel.Visibility == Visibility.Collapsed;
        Panel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (appears) AppDialog.AnnounceLiveRegion(_note);
    }

    internal bool Wanted => _copy.IsChecked == true;

    internal bool TakeOver => _takeOver.IsChecked == true;
}
