using System.IO;
using System.Windows;

namespace InterpolatIt.App;

/// <summary>What this is, whose work it contains, and under which licenses.</summary>
public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = Loc.T("about.version", typeof(AboutWindow).Assembly.GetName().Version?.ToString(3) ?? Loc.T("system.unknown"));
        string path = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt");
        try { NoticesText.Text = File.ReadAllText(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            NoticesText.Text = Loc.T("about.unreadable", path);
        }
    }
}
