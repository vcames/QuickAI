using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
namespace QuickAI
{
    public partial class ScreenshotWindow : Window
    {
        private System.Windows.Point _startPoint; 
        private System.Windows.Shapes.Rectangle? _selectionShape;  
        private Action<string> _onCompleted;
        public ScreenshotWindow(Action<string> onCompleted)
        {
            InitializeComponent();
            _onCompleted = onCompleted;
            this.Focus();
        }
        // Track the drag gesture and update the visible selection rectangle.
        private void Canvas_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            _startPoint = e.GetPosition(RootCanvas);
            _selectionShape = new System.Windows.Shapes.Rectangle
            {
                Stroke = System.Windows.Media.Brushes.Red,
                StrokeThickness = 2,
                Fill = new SolidColorBrush(System.Windows.Media.Color.FromArgb(50, 255, 255, 255))
            };
            Canvas.SetLeft(_selectionShape, _startPoint.X);
            Canvas.SetTop(_selectionShape, _startPoint.Y);
            RootCanvas.Children.Add(_selectionShape);
            RootCanvas.CaptureMouse();
        }
        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (RootCanvas.IsMouseCaptured && _selectionShape != null)
            {
                var currentPoint = e.GetPosition(RootCanvas);
                double x = Math.Min(_startPoint.X, currentPoint.X);
                double y = Math.Min(_startPoint.Y, currentPoint.Y);
                double w = Math.Abs(currentPoint.X - _startPoint.X);
                double h = Math.Abs(currentPoint.Y - _startPoint.Y);
                Canvas.SetLeft(_selectionShape, x);
                Canvas.SetTop(_selectionShape, y);
                _selectionShape.Width = w;
                _selectionShape.Height = h;
            }
        }
        private void Canvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (RootCanvas.IsMouseCaptured && _selectionShape != null)
            {
                RootCanvas.ReleaseMouseCapture();
                var currentPoint = e.GetPosition(RootCanvas);
                double x = Math.Min(_startPoint.X, currentPoint.X);
                double y = Math.Min(_startPoint.Y, currentPoint.Y);
                double w = Math.Abs(currentPoint.X - _startPoint.X);
                double h = Math.Abs(currentPoint.Y - _startPoint.Y);
                if (w > 10 && h > 10) 
                {
                    CaptureScreen((int)x, (int)y, (int)w, (int)h);
                }
                else
                {
                    this.DialogResult = false;
                    this.Close();
                }
            }
        }
        private void CaptureScreen(int x, int y, int w, int h)
        {
            // Capture the selected screen area and return it as a PNG data URL.
            try
            {
                using (var bitmap = new System.Drawing.Bitmap(w, h))
                {
                    using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                    {
                        graphics.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(w, h));
                    }
                    using (var ms = new MemoryStream())
                    {
                        bitmap.Save(ms, ImageFormat.Png);
                        var base64 = Convert.ToBase64String(ms.ToArray());
                        _onCompleted?.Invoke($"data:image/png;base64,{base64}");
                    }
                }
                this.DialogResult = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Screenshot failed: {ex.Message}");
                this.DialogResult = false;
            }
            finally
            {
                this.Close();
            }
        }
        protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                this.DialogResult = false;
                this.Close();
            }
            base.OnKeyDown(e);
        }
    }
}