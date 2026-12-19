using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace InterpolatIt.App;

/// <summary>What this is, whose work it contains, and under which licenses.</summary>
public partial class AboutWindow : Window
{
    private const string SupportPage = "https://ko-fi.com/keksz";

    /// <summary>Set when the app is built (StoreBuild in the project file); false unless it was built for the Store.</summary>
    private static bool StoreBuild => AppContext.TryGetSwitch("InterpolatIt.StoreBuild", out bool store) && store;

    public AboutWindow()
    {
        InitializeComponent();
        VersionText.Text = Loc.T("about.version", typeof(AboutWindow).Assembly.GetName().Version?.ToString(3) ?? Loc.T("system.unknown"));
        if (!StoreBuild)
        {
            SupportText.Visibility = Visibility.Visible;
            SupportLink.ToolTip = SupportPage;
            SupportLink.Click += (_, _) => OpenSupportPage();
        }
        string path = Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt");
        try { NoticesText.Text = File.ReadAllText(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            NoticesText.Text = Loc.T("about.unreadable", path);
        }
    }

    /// <summary>Hands the address to the default browser. The app itself contacts nothing.</summary>
    private void OpenSupportPage()
    {
        try { Process.Start(new ProcessStartInfo(SupportPage) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception error) { SupportLink.ToolTip = Loc.T("bench.browserFailed", error.Message); }
    }
}
