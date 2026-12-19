using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfBrush = System.Windows.Media.SolidColorBrush;
using WpfColor = System.Windows.Media.Color;
using WpfFontFamily = System.Windows.Media.FontFamily;
using WpfButton = System.Windows.Controls.Button;
using WpfCursors = System.Windows.Input.Cursors;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfOrientation = System.Windows.Controls.Orientation;

namespace MultiKeyDashboard.Modules.Displays;

/// <summary>
/// "Keep these display settings?" with a countdown (colours match the dark theme tokens: surface-1, border-strong, primary), like Windows shows after a resolution change.
/// Topmost on the primary monitor, works while the dashboard is hidden. Enter keeps, Esc reverts.
/// </summary>
internal sealed class ConfirmWindow : Window
{
    private static readonly WpfFontFamily Font = new("Segoe UI Variable Display, Segoe UI");
    private readonly TextBlock _countdown;
    private readonly TextBlock _detail;

    public event Action<bool>? Answered;

    public ConfirmWindow(string description)
    {
        Title = "Keep these display settings?";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = true;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseLayoutRounding = true;

        var title = new TextBlock
        {
            Text = "Keep these display settings?",
            FontFamily = Font, FontSize = 17, FontWeight = FontWeights.SemiBold,
            Foreground = new WpfBrush(WpfColor.FromRgb(0xED, 0xED, 0xED))
        };
        _detail = new TextBlock
        {
            Text = description,
            FontFamily = Font, FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxWidth = 380,
            Margin = new Thickness(0, 6, 0, 0),
            Foreground = new WpfBrush(WpfColor.FromRgb(0xA1, 0xA1, 0xA1))
        };
        _countdown = new TextBlock
        {
            FontFamily = Font, FontSize = 13, Margin = new Thickness(0, 12, 0, 0),
            Foreground = new WpfBrush(WpfColor.FromRgb(0xE0, 0xB4, 0x5A))
        };

        var keep = MakeButton("Keep changes", primary: true);
        keep.Click += (_, _) => Answer(true);
        var revert = MakeButton("Revert", primary: false);
        revert.Click += (_, _) => Answer(false);
        var buttons = new StackPanel { Orientation = WpfOrientation.Horizontal, HorizontalAlignment = WpfHorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(revert);
        buttons.Children.Add(keep);

        var stack = new StackPanel { MinWidth = 380 };
        stack.Children.Add(title);
        stack.Children.Add(_detail);
        stack.Children.Add(_countdown);
        stack.Children.Add(buttons);

        Content = new Border
        {
            Background = new WpfBrush(WpfColor.FromRgb(0x11, 0x11, 0x11)),
            BorderBrush = new WpfBrush(WpfColor.FromRgb(0x3A, 0x3A, 0x3A)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(24, 20, 24, 20),
            Margin = new Thickness(16),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 6, Opacity = 0.55, Color = Colors.Black },
            Child = stack
        };

        KeyDown += (_, e) => OnKey(e);
        Loaded += (_, _) => keep.Focus();
    }

    private static WpfButton MakeButton(string text, bool primary)
    {
        var bg = primary ? WpfColor.FromRgb(0x22, 0xC5, 0x5E) : WpfColor.FromRgb(0x26, 0x26, 0x26);
        var template = new ControlTemplate(typeof(WpfButton));
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        border.SetValue(Border.PaddingProperty, new Thickness(16, 8, 16, 8));
        var content = new FrameworkElementFactory(typeof(ContentPresenter));
        content.SetValue(ContentPresenter.HorizontalAlignmentProperty, WpfHorizontalAlignment.Center);
        border.AppendChild(content);
        template.VisualTree = border;
        return new WpfButton
        {
            Content = text,
            Template = template,
            Background = new WpfBrush(bg),
            Foreground = new WpfBrush(primary ? WpfColor.FromRgb(0x04, 0x13, 0x0A) : WpfColor.FromRgb(0xED, 0xED, 0xED)),
            FontFamily = Font, FontSize = 13, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(8, 0, 0, 0),
            Cursor = WpfCursors.Hand
        };
    }

    public void SetSecondsLeft(int seconds) =>
        _countdown.Text = $"Reverting to the previous settings in {seconds} s.";

    public void SetDescription(string text) => _detail.Text = text;

    private void OnKey(WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape) Answer(false);
        else if (e.Key == Key.Enter) Answer(true);
    }

    private bool _answered;

    private void Answer(bool keep)
    {
        if (_answered) return;
        _answered = true;
        Answered?.Invoke(keep);
    }
}
