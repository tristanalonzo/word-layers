using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WordLayers.Engine;

namespace WordLayers.App;

/// <summary>Dark dialogs: a question with buttons, and the project picker.</summary>
public static class Dialogs
{
    static Window MakeWindow(Window owner, string title, double width)
    {
        var w = new Window
        {
            Title = title, Owner = owner, Width = width, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, Style = (Style)owner.FindResource("DarkWindow"),
        };
        Native.DarkTitleBar(w);
        return w;
    }

    /// <summary>Ask a question. Returns the index of the button pressed, or -1 if the window was closed.</summary>
    public static int Ask(Window owner, string title, string message, params string[] buttons)
    {
        var w = MakeWindow(owner, title, 460);
        var result = -1;
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        for (var i = 0; i < buttons.Length; i++)
        {
            var index = i;
            var b = new Button
            {
                Content = buttons[i], Margin = new Thickness(8, 0, 0, 0), MinWidth = 84,
                IsDefault = i == 0, IsCancel = i == buttons.Length - 1 && buttons.Length > 1,
            };
            if (i == 0) b.Style = (Style)owner.FindResource("Primary");
            b.Click += (_, _) => { result = index; w.Close(); };
            row.Children.Add(b);
        }
        w.Content = new StackPanel
        {
            Margin = new Thickness(20, 18, 20, 18),
            Children =
            {
                new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.None,
                                Margin = new Thickness(0, 0, 0, 18), LineHeight = 20 },
                row,
            },
        };
        w.ShowDialog();
        return result;
    }

    /// <summary>Pick a CapCut project. Returns the folder, or null.</summary>
    public static string? PickProject(Window owner, bool canCancel)
    {
        var w = MakeWindow(owner, "Open a CapCut project", 560);
        string? chosen = null;
        var list = new ListBox { MaxHeight = 380, Margin = new Thickness(0, 12, 0, 12) };
        foreach (var p in Files.ListProjects())
        {
            var item = new DockPanel { Tag = p.Path };
            var when = new TextBlock
            {
                Text = p.Modified.ToString("g"), Foreground = (Brush)owner.FindResource("Dim"), FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
            };
            DockPanel.SetDock(when, Dock.Right);
            item.Children.Add(when);
            item.Children.Add(new TextBlock { Text = p.Name, VerticalAlignment = VerticalAlignment.Center });
            list.Items.Add(new ListBoxItem { Content = item, Tag = p.Path });
        }
        void Choose(string? path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            chosen = path.Trim().Trim('"');
            w.Close();
        }
        list.KeyDown += (_, e) => { if (e.Key == Key.Enter) Choose((list.SelectedItem as ListBoxItem)?.Tag as string); };
        list.PreviewMouseLeftButtonUp += (_, _) =>
        {
            if (list.SelectedItem is ListBoxItem { Tag: string path }) Choose(path);
        };

        var path = new TextBox { Tag = "or paste a project folder path" };
        path.KeyDown += (_, e) => { if (e.Key == Key.Enter) Choose(path.Text); };
        var browse = new Button { Content = "Browse…", Margin = new Thickness(8, 0, 0, 0) };
        browse.Click += (_, _) =>
        {
            var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a CapCut project folder" };
            if (Files.DraftsRoot() is { } root) dlg.InitialDirectory = root;
            if (dlg.ShowDialog(w) == true) Choose(dlg.FolderName);
        };
        var open = new Button { Content = "Open", Margin = new Thickness(8, 0, 0, 0), Style = (Style)owner.FindResource("Primary") };
        open.Click += (_, _) => Choose(path.Text.Length > 0 ? path.Text : (list.SelectedItem as ListBoxItem)?.Tag as string);
        var bottom = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(browse);
        buttons.Children.Add(open);
        if (canCancel)
        {
            var cancel = new Button { Content = "Cancel", Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            cancel.Click += (_, _) => w.Close();
            buttons.Children.Add(cancel);
        }
        DockPanel.SetDock(buttons, Dock.Right);
        bottom.Children.Add(buttons);
        bottom.Children.Add(path);

        var stack = new StackPanel { Margin = new Thickness(20, 16, 20, 18) };
        stack.Children.Add(new TextBlock
        {
            Text = "Close CapCut before you save changes here.", Style = (Style)owner.FindResource("Hint"),
        });
        if (list.Items.Count > 0) stack.Children.Add(list);
        else stack.Children.Add(new TextBlock
        {
            Text = "No projects were found in CapCut's default folder. Paste your project folder path below, or browse to it.",
            Style = (Style)owner.FindResource("Hint"), Margin = new Thickness(0, 12, 0, 12),
        });
        stack.Children.Add(bottom);
        w.Content = stack;
        w.ShowDialog();
        return chosen;
    }
}
