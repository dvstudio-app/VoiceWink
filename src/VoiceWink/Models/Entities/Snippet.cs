namespace VoiceWink.Models.Entities;

/// <summary>DCT-14: a saved text, pasted when the whole dictation is its trigger phrase.</summary>
public class Snippet
{
    public int Id { get; set; }
    public string Trigger { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    public DateTime DateAdded { get; set; } = DateTime.UtcNow;
}
