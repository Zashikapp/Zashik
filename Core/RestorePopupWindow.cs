using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Zashik.Core;

public sealed class RestorePopupWindow : Window
{
    private readonly DispatcherTimer _timer;
    private readonly System.Windows.Controls.Button _restoreBtn;
    private int _secondsLeft = 6;
    private readonly Action _onRestore;

    public RestorePopupWindow(Action onRestore)
    {
        _onRestore = onRestore;

        Title = "Zashik — Restore Session";
        Width = 356;
        Height = 136;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Topmost = true;
        ShowInTaskbar = false;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Icon = IconFactory.CreateWindowIcon("Normal");

        var workArea = SystemParameters.WorkArea;
        Left = workArea.Right - Width - 16;
        Top = workArea.Bottom - Height - 16;

        var outerBorder = new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 255, 255)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(226, 232, 240)),
            BorderThickness = new Thickness(1.2),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(16, 13, 16, 13)
        };

        var body = new StackPanel();

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
        var leftHead = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        leftHead.Children.Add(new System.Windows.Controls.Image
        {
            Source = IconFactory.CreateWindowIcon("Normal"),
            Width = 20,
            Height = 20,
            Margin = new Thickness(0, 0, 8, 0)
        });
        leftHead.Children.Add(new TextBlock
        {
            Text = "Back to Normal Mode",
            FontWeight = FontWeights.Bold,
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 23, 42))
        });
        header.Children.Add(leftHead);

        var pill = new Border
        {
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(220, 252, 231)),
            CornerRadius = new CornerRadius(99),
            Padding = new Thickness(8, 2, 8, 2),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            Child = new TextBlock
            {
                Text = "NORMAL",
                FontSize = 9.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(5, 150, 105))
            }
        };
        DockPanel.SetDock(pill, Dock.Right);
        header.Children.Add(pill);
        body.Children.Add(header);

        body.Children.Add(new TextBlock
        {
            Text = "Reopen your previously saved browser tabs and apps?",
            FontSize = 11.5,
            Margin = new Thickness(0, 0, 0, 13),
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(71, 85, 105))
        });

        var btnRow = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right
        };

        var keepCleanBtn = new System.Windows.Controls.Button
        {
            Content = "Keep Clean",
            Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(0, 0, 8, 0),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(244, 246, 250)),
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(51, 65, 85)),
            BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(203, 213, 225)),
            BorderThickness = new Thickness(1),
            FontSize = 11.3,
            FontWeight = FontWeights.SemiBold,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        keepCleanBtn.Click += (_, _) => Close();

        _restoreBtn = new System.Windows.Controls.Button
        {
            Content = $"Restore ({_secondsLeft}s)",
            Padding = new Thickness(14, 6, 14, 6),
            Background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(15, 23, 42)),
            Foreground = System.Windows.Media.Brushes.White,
            BorderThickness = new Thickness(0),
            FontWeight = FontWeights.SemiBold,
            FontSize = 11.3,
            Cursor = System.Windows.Input.Cursors.Hand
        };
        _restoreBtn.Click += (_, _) =>
        {
            _timer?.Stop();
            Close();
            _onRestore();
        };

        btnRow.Children.Add(keepCleanBtn);
        btnRow.Children.Add(_restoreBtn);
        body.Children.Add(btnRow);

        outerBorder.Child = body;
        Content = outerBorder;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            _secondsLeft--;
            if (_secondsLeft <= 0)
            {
                _timer.Stop();
                Close();
            }
            else
            {
                _restoreBtn.Content = $"Restore ({_secondsLeft}s)";
            }
        };
        Loaded += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }
}
