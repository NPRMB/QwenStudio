using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal sealed partial class Desk
{
    Brush Tone(string key) { return (Brush)win.FindResource(key); }
    readonly Random dice = new Random();
    void SetupView()
    {
        B("minimize").Click += delegate { win.WindowState = WindowState.Minimized; };
        B("maximize").Click += delegate {
            win.WindowState = win.WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        };
        B("quit").Click += delegate { win.Close(); };
        win.StateChanged += delegate {
            bool full = win.WindowState == WindowState.Maximized;
            At<Grid>("shellRoot").Margin = new Thickness(full ? SystemParameters.WindowResizeBorderThickness.Left + SystemParameters.WindowNonClientFrameThickness.Left : 0);
            B("maximize").Content = full ? "\uE923" : "\uE922";
            B("maximize").ToolTip = full ? "还原" : "最大化";
        };
        win.PreviewKeyDown += (s, e) => {
            if (e.Handled || DiffOpen || DirectorOpen || At<Grid>("zoom").Visibility != Visibility.Visible) return;
            if (e.Key == Key.Escape) { Expand(false); e.Handled = true; }
            else if (e.Key == Key.Enter) e.Handled = true;
            else if (Keyboard.Modifiers == ModifierKeys.None && (e.Key == Key.Left || e.Key == Key.Right))
                e.Handled = BrowseResult(e.Key == Key.Left ? -1 : 1);
        };
        win.KeyDown += (s, e) => {
            if (e.Handled || DiffOpen || DirectorOpen || At<Grid>("zoom").Visibility == Visibility.Visible || Keyboard.Modifiers != ModifierKeys.None) return;
            if (e.Key != Key.Left && e.Key != Key.Right) return;
            if (Keyboard.FocusedElement is TextBox || Keyboard.FocusedElement is PasswordBox || Keyboard.FocusedElement is ComboBox || At<Grid>("dial").IsKeyboardFocusWithin) return;
            if (pages[Mode].Count > 1 && BrowseResult(e.Key == Key.Left ? -1 : 1)) e.Handled = true;
        };
        B("expand").Click += delegate { Expand(true); };
        B("shrink").Click += delegate { Expand(false); };
        At<Image>("zoomImage").MouseLeftButtonUp += delegate { Expand(false); };
        B("copy").Click += delegate {
            try {
                var source = At<Image>("preview").Source as BitmapSource;
                if (source != null) { Clipboard.SetImage(source); CopyFeedback(); Say("图片已复制"); }
            }
            catch (Exception) { Say("剪贴板正忙，请重试"); }
        };
        B("roll").Click += delegate {
            RandomSeed.IsChecked = false;
            Box("seed").Text = dice.Next().ToString();
        };
        At<Grid>("blank").SizeChanged += delegate { FitCanvas(); };
        var panel = At<Panel>("sizes");
        foreach (string label in new[] { "1:1", "7:9", "9:7", "4:7", "7:4" })
        {
            int index = panel.Children.Count;
            var b = new Button {
                Margin = new Thickness(index == 0 ? 0 : 7,0,0,0), Padding = new Thickness(0,5,0,5),
                ToolTip = widths[index] + " × " + heights[index]
            };
            AutomationProperties.SetName(b, label);
            double scale = 24.0 / Math.Max(widths[index], heights[index]);
            var shape = new Border {
                Width = Math.Round(widths[index]*scale), Height = Math.Round(heights[index]*scale),
                BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(2),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            shape.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("Foreground") { Source = b });
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new Border { Child = shape, Height = 26 });
            stack.Children.Add(new TextBlock { Text = label, FontFamily = new FontFamily("Segoe UI"),
                FontWeight = FontWeights.SemiBold, FontSize = 13, Margin = new Thickness(0,4,0,0),
                HorizontalAlignment = HorizontalAlignment.Center });
            b.Content = stack;
            b.Click += delegate { Pick(index); };
            panel.Children.Add(b);
        }
    }

    void FitCanvas()
    {
        Grid host = At<Grid>("blank");
        double scale = Math.Min(host.ActualWidth / Math.Max(1,outputW), host.ActualHeight / Math.Max(1,outputH));
        Grid paper = At<Grid>("artboard");
        paper.Width = Math.Floor(outputW * scale);
        paper.Height = Math.Floor(outputH * scale);
        L("canvasSize").Text = L("pixels").Text;
    }

    void Expand(bool on)
    {
        if (on && DirectorOpen) CloseDirector();
        var layer = At<Grid>("zoom");
        layer.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        At<Image>("zoomImage").Source = on ? At<Image>("preview").Source : null;
        At<Grid>("workspace").IsEnabled = !on && !DirectorOpen;
        if(on) Reveal(At<Image>("zoomImage"));
        SetAmbient();
        if (on) B("shrink").Focus(); else B("expand").Focus();
    }

    void DisplayMemory(string name, double free, double total)
    {
        double used = Math.Max(0, total - free);
        L("gpu").Text = name + "     ·     显存 已用  " + used.ToString("0.0") + " / " + total.ToString("0.#") + " GB";
        L("queueText").Text = "队列  " + queue;
        var rail = At<Border>("vramRail");
        rail.Visibility = total > 0 ? Visibility.Visible : Visibility.Collapsed;
        rail.ToolTip = "显存 已用 " + used.ToString("0.0") + " GB，可用 " + free.ToString("0.0") + " GB";
        At<Border>("vram").Width = total > 0 ? rail.Width * Math.Max(0, Math.Min(1,used / total)) : 0;
        At<Border>("vram").SetResourceReference(Border.BackgroundProperty,free < 1 && !WorkActive ? "warning" : "mint");
    }
}
