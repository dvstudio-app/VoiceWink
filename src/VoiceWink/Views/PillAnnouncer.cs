using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using VoiceWink.Helpers;
using VoiceWink.Models.Enums;

namespace VoiceWink.Views;

/// <summary>A11Y-5: what a screen reader says when the pill changes; the pill never has the focus, so nothing else says it.</summary>
internal static class PillAnnouncer
{
    // Static: a recreated pill window renders the same pill again and must not repeat it.
    private static PillPresentation? _last;

    /// <summary>The element a screen reader reads: its own text, because the visible line carries a clock and is hidden while recording.</summary>
    internal static TextBlock CreateSpokenLine()
    {
        // Transparent, not collapsed: a collapsed element is not in the automation tree.
        var line = new TextBlock
        {
            FontSize = 12,
            Foreground = AppTheme.TransparentBrush,
            HighContrastAdjustment = ElementHighContrastAdjustment.None, // a contrast theme would draw the text
            IsHitTestVisible = false
        };
        AutomationProperties.SetLiveSetting(line, AutomationLiveSetting.Polite);
        return line;
    }

    /// <summary>Speaks what <paramref name="current"/> changed on the pill; called after every full render.</summary>
    internal static void Announce(TextBlock spokenLine, PillPresentation? current, bool startSoundOn)
    {
        var text = Announcement(_last, current, startSoundOn);
        _last = current;
        if (text is not null)
        {
            spokenLine.Text = text;
            AppDialog.AnnounceLiveRegion(spokenLine);
        }
        else if (current is null or { Content: PillContent.Pipeline { State: RecordingState.Starting or RecordingState.Recording, Notice: null } })
        {
            spokenLine.Text = ""; // an earlier result must not stay readable under a recording
        }
    }

    /// <summary>The line to speak for <paramref name="current"/>, or null when it brings nothing new after <paramref name="previous"/>.</summary>
    internal static string? Announcement(PillPresentation? previous, PillPresentation? current, bool startSoundOn)
    {
        if (current is null || Line(current.Content) is not { } line)
            return null;

        // Two messages with the same words are two events, and only their handles differ.
        var same = previous is not null && Line(previous.Content) == line
            && (current.Content is not (PillContent.Message or PillContent.Affordance) || previous.Handle == current.Handle);

        // The microphone is open: the start sound is the cue, and without it only the start is spoken, never a pill shown again mid-take.
        var speaksStart = !startSoundOn
            && current.Content is PillContent.Pipeline { State: RecordingState.Recording }
            && previous?.Content is PillContent.Pipeline { State: RecordingState.Starting } or PillContent.Download;
        if (same || current.Content is PillContent.Pipeline { State: RecordingState.Recording, Notice: null })
            return speaksStart ? "Recording" : null;

        return line;
    }

    /// <summary>The pill's words without the clock and percentages, which would be read out on every tick.</summary>
    private static string? Line(PillContent content) => content switch
    {
        PillContent.Message message => message.Text,
        PillContent.Affordance affordance => affordance.Text,
        PillContent.Pipeline { Notice: { } notice } => notice,
        PillContent.Pipeline { State: RecordingState.Recording } => "Recording",
        PillContent.Pipeline { State: RecordingState.Transcribing or RecordingState.Enhancing } working =>
            (working with { LongWait = false }).StatusLineAt(default),
        PillContent.Download download => DownloadProgressText.IsVerifying(download.Fraction)
            ? "Verifying model..."
            : "Downloading model...",
        PillContent.ImageJob job => job.Notice ?? job.Progress ?? "Generating image...",
        _ => null,
    };
}
