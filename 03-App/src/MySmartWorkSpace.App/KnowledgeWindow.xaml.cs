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
        KeywordsText.Text = entry.Keywords.Count == 0
            ? $"Zuletzt geändert: {entry.UpdatedAt.ToLocalTime():g}"
            : $"Stichwörter: {string.Join(", ", entry.Keywords)}  ·  Zuletzt geändert: {entry.UpdatedAt.ToLocalTime():g}";
        Body.Markdown = entry.Content;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
