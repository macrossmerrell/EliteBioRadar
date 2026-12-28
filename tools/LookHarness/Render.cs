// render <out folder> <body name>...   draws each body with the app's own shader scene and saves a PNG, so a shader change can be looked at.
// The window sits behind every other window; PrintWindow reads what the GPU drew (RenderTargetBitmap cannot run these shaders).
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using EliteBioRadar;
using Application = System.Windows.Application;
using Color = System.Windows.Media.Color;

static class Render
{
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    public static int Run(string outDir, List<(BodyScanDetail Body, string Icon, double StarK, double DistM, double Flux)> bodies)
    {
        Directory.CreateDirectory(outDir);
        int code = 0;
        var thread = new Thread(() =>
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            foreach (var b in bodies)
            {
                var scene = PlanetShaderScenes.Build(b.Body, b.Icon, 440, 440, 40.0, 0, b.StarK, b.DistM, b.Flux);
                if (scene == null) { Console.Error.WriteLine($"no shader scene for {b.Body.BodyName} (tier {RenderCapability.Tier >> 16}, {b.Icon})"); code = 1; continue; }
                var grid = new Grid { Width = 440, Height = 440, Background = new SolidColorBrush(Color.FromRgb(5, 8, 12)) };
                foreach (var layer in scene.Layers) grid.Children.Add(layer);
                var w = new Window { WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight,
                    Left = 0, Top = 0, ShowInTaskbar = false, ShowActivated = false, Content = grid };
                w.Show();
                SetWindowPos(new WindowInteropHelper(w).Handle, (IntPtr)1, 0, 0, 0, 0, 0x13);   // to the bottom of the pile, no move, size or focus
                var wait = new DispatcherFrame();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                timer.Tick += (_, __) => { timer.Stop(); wait.Continue = false; };
                timer.Start();
                Dispatcher.PushFrame(wait);
                var scale = PresentationSource.FromVisual(w)!.CompositionTarget!.TransformToDevice;
                using var bmp = new System.Drawing.Bitmap((int)(440 * scale.M11), (int)(440 * scale.M22));
                using (var g = System.Drawing.Graphics.FromImage(bmp))
                {
                    var dc = g.GetHdc();
                    PrintWindow(new WindowInteropHelper(w).Handle, dc, 2);
                    g.ReleaseHdc(dc);
                }
                bmp.Save(Path.Combine(outDir, b.Body.BodyName + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                w.Close();
            }
            app.Shutdown();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return code;
    }
}
