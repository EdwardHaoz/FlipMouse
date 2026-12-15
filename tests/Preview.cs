using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FlipMouse
{
    internal class Preview
    {
        [STAThread]
        static void Main(string[] args)
        {
            new Application();
            foreach (bool active in new[] {true, false})
            using (var app = new App())
            {
                var root = (FrameworkElement)app.Window.Content;
                var pad = (Border)app.Window.FindName("ClickPad");
                var left = (TextBlock)app.Window.FindName("LeftCount");
                var right = (TextBlock)app.Window.FindName("RightCount");
                app.Paint(new Snapshot {
                    Active = active, Shortcut = active ? "Ctrl + Alt + 空格" : "Ctrl + Shift + F11",
                    Options = active ? Options.Scroll | Options.Swap : Options.Keys,
                });
                app.Window.Content = null;
                System.Windows.Documents.TextElement.SetFontFamily(root, app.Window.FontFamily);
                System.Windows.Documents.TextElement.SetFontSize(root, app.Window.FontSize);
                System.Windows.Documents.TextElement.SetForeground(root, app.Window.Foreground);
                TextOptions.SetTextFormattingMode(root, TextFormattingMode.Ideal);
                root.UseLayoutRounding = true;
                // Real WPF visual tree, rendered off-screen. No tray or input thread.
                {
                    double w = 442;
                    root.Measure(new Size(w, Double.PositiveInfinity));
                    double h = Math.Ceiling(root.DesiredSize.Height);
                    root.Arrange(new Rect(0, 0, w, h));
                    root.UpdateLayout();
                    if (Math.Abs(root.ActualWidth - 406) > 0.1) throw new Exception("Invalid preview width.");
                    var visual = new DrawingVisual();
                    using (DrawingContext d = visual.RenderOpen())
                    {
                        d.DrawRectangle(app.Window.Background, null, new Rect(0, 0, w, h));
                        d.DrawRectangle(new VisualBrush(root), null,
                            new Rect(root.Margin.Left, root.Margin.Top, root.ActualWidth, root.ActualHeight));
                    }
                    Console.WriteLine("Window content {0} x {1} DIP", w, h);
                    if (h > 595 || h < 535) throw new Exception("Unexpected layout bounds.");
                    var bitmap = new RenderTargetBitmap((int)w * 2, (int)h * 2, 192, 192, PixelFormats.Pbgra32);
                    bitmap.Render(visual);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using (var file = File.Create(Path.Combine(args[0], active ? "active.png" : "paused.png")))
                        encoder.Save(file);
                    foreach (var button in new[] { MouseButton.Left, MouseButton.Right, MouseButton.Left })
                        pad.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, button)
                            { RoutedEvent = Mouse.PreviewMouseDownEvent });
                    if (!left.Text.EndsWith("2") || !right.Text.EndsWith("1"))
                        throw new Exception("WPF click pad count mismatch.");
                    Console.WriteLine("PASS: independent click pad counters.");
                }
            }
        }
    }
}
