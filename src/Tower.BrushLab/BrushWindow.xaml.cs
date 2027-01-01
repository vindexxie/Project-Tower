using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Tower.Hammer;

namespace Tower.BrushLab;

public partial class BrushWindow : Window
{
    private CancellationTokenSource? run;
    private bool closing;

    public BrushWindow()
    {
        InitializeComponent();
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null && !File.Exists(Path.Combine(folder.FullName, "Tower.slnx"))) folder = folder.Parent;
        Directory.SetCurrentDirectory(folder?.FullName ?? AppContext.BaseDirectory);
    }

    private void State(string stage, string message)
    {
        Stage.Text = stage;
        Message.Text = message;
    }

    private async void Refresh(object sender, RoutedEventArgs e)
    {
        Reload.IsEnabled = Start.IsEnabled = Editors.IsEnabled = false;
        Editors.ItemsSource = null;
        State("Finding Hammer…", "Only empty or dedicated Tower test editors are eligible.");
        try
        {
            var choices = await Task.Run(() => LiveTrial.Available().ToArray());
            Editors.ItemsSource = choices;
            if (choices.Length == 1) Editors.SelectedIndex = 0;
            else if (choices.Length == 0)
                State("No test editor available", "Open a separate stock Garry’s Mod Hammer with no maps or dialogs, then refresh. Leave any other work open.");
            else State("Choose a test editor", "Several instances are running. Select the dedicated test process.");
        }
        catch (Exception ex) { State("Could not inspect Hammer", ex.Message); }
        finally { Reload.IsEnabled = Editors.IsEnabled = true; }
    }

    private void SelectEditor(object sender, SelectionChangedEventArgs e)
    {
        Start.IsEnabled = run == null && Editors.SelectedItem is LabEditor;
        if (Start.IsEnabled)
            State("Ready", "Keep your mouse and keyboard still during the test. Any input stops further actions and may leave the test brush in place.");
    }

    private void ShowUpdate(TrialUpdate update)
    {
        Report.Visibility = Visibility.Visible;
        Report.Text = "Local record  /  artifacts\\live\\" + Path.GetFileName(update.Folder) + "\\events.jsonl";
        switch (update.Step)
        {
            case "before": Before.Text = update.Solids.ToString(); break;
            case "inserted": Inserted.Text = update.Solids.ToString(); break;
            case "undone": Undone.Text = update.Solids.ToString(); break;
            case "unsaved-marker": State("Earlier edit staged", "The marker is unsaved. Tower will check its material after undo."); break;
            case "review": State("Lamp verified", "Tower will recheck the selected object and history before undoing the lamp in four seconds."); break;
            case "undo-lamp.started": State("Checking undo…", "Reading the live map and Hammer’s redo entry."); break;
        }
    }

    private async void Run(object sender, RoutedEventArgs e)
    {
        if (run != null || Editors.SelectedItem is not LabEditor target) return;
        var mode = Preserve.IsChecked == true ? TrialMode.PreservePriorEdit : TrialMode.InMemory;
        using var source = new CancellationTokenSource();
        run = source;
        Editors.IsEnabled = Reload.IsEnabled = Start.IsEnabled = Preserve.IsEnabled = false;
        Stop.IsEnabled = true;
        Before.Text = Inserted.Text = Undone.Text = "—";
        Report.Visibility = Visibility.Collapsed;
        try
        {
            State("Starting in two seconds…", "Please leave the mouse and keyboard still until the test finishes.");
            await Task.Delay(2000, source.Token);
            State("Opening fresh maps…", "Checking document handles and measuring the source brush.");
            await Task.Run(() => LiveTrial.Run(target.GameRoot, target.Pid, mode, source.Token,
                update => Dispatcher.Invoke(() => ShowUpdate(update)), 4));
            State("Undo verified", mode == TrialMode.PreservePriorEdit
                ? "The light brush is gone. The earlier marker and its undo entry remain. The room file is unchanged."
                : "The light brush is gone. The original six solids remain and the room file is unchanged.");
        }
        catch (Exception ex)
        {
            State("Test stopped", (ex is OperationCanceledException ? "Stopped on request." : ex.Message) +
                " Inspect the test window. No automatic rollback will run.");
        }
        finally
        {
            run = null;
            Stop.IsEnabled = false;
            Reload.IsEnabled = Editors.IsEnabled = Start.IsEnabled = Preserve.IsEnabled = true;
            if (closing) Close();
        }
    }

    private void Cancel(object sender, RoutedEventArgs e) => run?.Cancel();

    private void ClosingWindow(object? sender, CancelEventArgs e)
    {
        if (run == null) return;
        closing = true;
        e.Cancel = true;
        run.Cancel();
    }
}
