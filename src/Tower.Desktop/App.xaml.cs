using System.Windows;
namespace Tower.Desktop;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Window window = e.Args.FirstOrDefault() is "--legacy" or "--render" or "--render-review" or
            "--exercise-offline" or "--exercise" or "--exercise-modes" ? new Workspace() : new AgentWindow(e.Args);
        window.Show();
    }
}
