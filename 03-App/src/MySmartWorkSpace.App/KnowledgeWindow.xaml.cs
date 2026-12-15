using System.Windows;
using MySmartWorkSpace.Core.Domain;

namespace MySmartWorkSpace.App;

/// <summary>Read-only view of one knowledge entry (opened from the knowledge list).</summary>
public partial class KnowledgeWindow : Window
{
    public KnowledgeWindow(KnowledgeEntry entry)
    {
        InitializeComponent();
        Title = entry.Title;
        TitleText.Text = entry.Title;
        var origin = entry.Origin switch
        {
            KnowledgeOrigin.Requested => "auf deinen Wunsch gespeichert",
            KnowledgeOrigin.Approved => "nach deiner Freigabe gespeichert",
            KnowledgeOrigin.Modified => "⚠ außerhalb der App geändert (Sparky befolgt diesen Eintrag nicht)",
            _ => entry.SavedAt is null && entry.Origin == KnowledgeOrigin.Legacy ? "ältere Fassung ohne Herkunftsangabe" : string.Empty,
        };
        var saved = entry.SavedAt is { } at ? $"  ·  Gespeichert: {at.ToLocalTime():g}" : string.Empty;
        var tail = string.IsNullOrEmpty(origin) ? string.Empty : "  ·  " + origin;
        KeywordsText.Text = entry.Keywords.Count == 0
            ? $"Zuletzt geändert: {entry.UpdatedAt.ToLocalTime():g}{saved}{tail}"
            : $"Stichwörter: {string.Join(", ", entry.Keywords)}  ·  Zuletzt geändert: {entry.UpdatedAt.ToLocalTime():g}{saved}{tail}";
        Body.Markdown = entry.Content;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
