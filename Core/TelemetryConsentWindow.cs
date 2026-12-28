using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Zashik.Core;

public sealed class TelemetryConsentWindow : Window
{
    public bool UserAllowed { get; private set; }

    public TelemetryConsentWindow(Window? owner, AppSettings settings, bool isAdmin, string appVer, string mode, bool hotkeyOk)
    {
        Title = "Zashik — Anonymous Stats (Optional)";
        Width = 430;
        Height = 264;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        Owner = owner;
        Icon = IconFactory.CreateWindowIcon(mode);
        Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 255, 255));
        FontFamily = new System.Windows.Media.FontFamily("Segoe UI");

        var rootGrid = new Grid();
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var strip = new Border { Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(22, 163, 74)) };
        Grid.SetColumn(strip, 0);
        rootGrid.Children.Add(strip);

        var body = new StackPanel { Margin = new Thickness(18, 16, 18, 16) };

        var header = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        header.Children.Add(new System.Windows.Controls.Image
        {
            Source = IconFactory.CreateWindowIcon(mode),
            Width = 24, Height = 24, Margin = new Thickness(0, 0, 9, 0)
        });
        header.Children.Add(new TextBlock
        {
            Text = "Help improve Zashik? (Optional)",
            FontSize = 14.5,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 23, 42)),
            VerticalAlignment = VerticalAlignment.Center
        });
        body.Children.Add(header);

        body.Children.Add(new TextBlock
        {
            Text = "Send anonymous RAM/CPU before-after numbers, hardware tier (OS, CPU brand, RAM size, GPU vendor), and scrubbed crash codes so fixes target real PCs.",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11.7,
            LineHeight = 17,
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
            Margin = new Thickness(0, 0, 0, 8)
        });

        body.Children.Add(new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 250, 252)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(226, 232, 240)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7),
            Margin = new Thickness(0, 0, 0, 14),
            Child = new TextBlock
            {
                Text = "Never collected: username, PC name, IP address, files, browser tabs, running app names, or file paths.",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 10.9,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105))
            }
        });

        var actions = new DockPanel();

        var previewBtn = new System.Windows.Controls.Button
        {
            Content = "Preview exact data",
            Padding = new Thickness(10, 6, 10, 6),
            Background = System.Windows.Media.Brushes.Transparent,
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(2, 132, 199)),
            BorderThickness = new Thickness(0),
            FontSize = 11.3,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        previewBtn.Click += (_, _) => ShowPreview(this, settings, isAdmin, appVer, mode, hotkeyOk);
        DockPanel.SetDock(previewBtn, Dock.Left);
        actions.Children.Add(previewBtn);

        var rightBtns = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = System.Windows.HorizontalAlignment.Right };

        var noBtn = new System.Windows.Controls.Button
        {
            Content = "No thanks",
            Width = 96,
            Height = 32,
            Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(241, 245, 249)),
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 23, 42)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225)),
            BorderThickness = new Thickness(1),
            FontSize = 11.6,
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        noBtn.Click += (_, _) => { UserAllowed = false; DialogResult = true; Close(); };

        var allowBtn = new System.Windows.Controls.Button
        {
            Content = "Allow",
            Width = 96,
            Height = 32,
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(241, 245, 249)),
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(21, 128, 61)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(134, 239, 172)),
            BorderThickness = new Thickness(1.2),
            FontSize = 11.6,
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        allowBtn.Click += (_, _) => { UserAllowed = true; DialogResult = true; Close(); };

        rightBtns.Children.Add(noBtn);
        rightBtns.Children.Add(allowBtn);
        actions.Children.Add(rightBtns);
        body.Children.Add(actions);

        Grid.SetColumn(body, 1);
        rootGrid.Children.Add(body);
        Content = rootGrid;
    }

    public static void ShowPreview(Window? owner, AppSettings settings, bool isAdmin, string appVer, string mode, bool hotkeyOk)
    {
        string json = TelemetryHelper.BuildPreviewJson(settings, isAdmin, appVer, mode, hotkeyOk);
        string statusLine = TelemetryHelper.IsEndpointConfigured
            ? $"Endpoint: {TelemetryHelper.EndpointUrl}"
            : "Endpoint: Not configured yet (no network calls are sent until release URL is set).";

        var win = new Window
        {
            Title = "Zashik — Exact Telemetry Payload Preview",
            Width = 490,
            Height = 470,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
            Owner = owner,
            Icon = IconFactory.CreateWindowIcon(mode),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(248, 250, 252)),
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI")
        };

        var panel = new Grid { Margin = new Thickness(16) };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var top = new TextBlock
        {
            Text = $"{statusLine}\nSample JSON sent when opted in (daily heartbeat + mode switch + errors):",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 11.2,
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
            Margin = new Thickness(0, 0, 0, 10)
        };
        Grid.SetRow(top, 0);
        panel.Children.Add(top);

        var box = new System.Windows.Controls.TextBox
        {
            Text = json,
            IsReadOnly = true,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"),
            FontSize = 11.2,
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 23, 42)),
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(226, 232, 240)),
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(30, 41, 59)),
            Padding = new Thickness(10),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        Grid.SetRow(box, 1);
        panel.Children.Add(box);

        var closeBtn = new System.Windows.Controls.Button
        {
            Content = "Close",
            Width = 90,
            Height = 30,
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 255, 255)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225)),
            BorderThickness = new Thickness(1),
            Cursor = System.Windows.Input.Cursors.Hand
        };
        closeBtn.Click += (_, _) => win.Close();
        Grid.SetRow(closeBtn, 2);
        panel.Children.Add(closeBtn);

        win.Content = panel;
        win.ShowDialog();
    }
}
