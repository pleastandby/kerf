using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Kerf.Engine;
using Kerf.Engine.BehaviourLab;
using Kerf.Model;

namespace Kerf.UI.BehaviourLab
{
    public class BehaviourLabPreviewHost : FrameworkElement
    {
        private readonly GpuRenderer _renderer;
        private readonly RetainedSceneGraph _sceneGraph;
        private readonly VisualCollection _visuals;
        private readonly DrawingVisual _chromeVisual;
        private BehaviourSession _session;

        private double _zoomScale = 1.0;
        private Point _panOffset = new Point(0.0, 0.0);
        private bool _autoFit = true;
        private bool _isPanning = false;
        private Point _panStartScreen;
        private Point _panStartOffset;

        public event EventHandler ViewportChanged;

        public RetainedSceneGraph SceneGraph
        {
            get { return _sceneGraph; }
        }

        public double ZoomScale
        {
            get { return _zoomScale; }
        }

        public bool AutoFit
        {
            get { return _autoFit; }
            set
            {
                _autoFit = value;
                if (_autoFit) FitToView();
                else InvalidateVisual();
            }
        }

        public BehaviourLabPreviewHost()
        {
            _renderer = new GpuRenderer();
            _sceneGraph = new RetainedSceneGraph(_renderer);
            _visuals = new VisualCollection(this);
            _visuals.Add(_sceneGraph.RootVisual);
            _chromeVisual = new DrawingVisual();
            _visuals.Add(_chromeVisual);

            ClipToBounds = true;
            Focusable = true;
            Cursor = Cursors.Arrow;

            SizeChanged += (s, e) =>
            {
                if (_autoFit) FitToView();
                else RefreshScene();
            };

            MouseDown += OnPreviewMouseDown;
            MouseMove += OnPreviewMouseMove;
            MouseUp += OnPreviewMouseUp;
            MouseWheel += OnPreviewMouseWheel;
            MouseLeave += (s, e) =>
            {
                if (_session != null) _session.DispatchCanvasPointerLeave();
            };
        }

        public void AttachSession(BehaviourSession session)
        {
            _session = session;
            SynchronizeScene();
            FitToView();
        }

        public void SynchronizeScene()
        {
            if (_session == null || _session.Runtime == null || _session.Runtime.Document == null)
            {
                _sceneGraph.Clear();
                InvalidateVisual();
                return;
            }
            var page = _session.Runtime.Document.GetActivePage();
            _sceneGraph.Synchronize(page);
            RefreshScene();
        }

        public void RefreshScene()
        {
            if (_session == null || _session.Runtime == null || _session.Runtime.Document == null)
            {
                InvalidateVisual();
                return;
            }
            var page = _session.Runtime.Document.GetActivePage();
            if (page != null)
            {
                _renderer.CurrentPage = page;
                _sceneGraph.InvalidateAll();
                Rect viewRect = GetVisibleCanvasRect();
                _sceneGraph.UpdateAndRender(viewRect, Math.Max(0.1, _zoomScale));
            }
            InvalidateVisual();
        }

        public void SetZoom(double zoom)
        {
            _autoFit = false;
            _zoomScale = Math.Max(0.1, Math.Min(6.0, zoom));
            CenterViewportInHost();
            RefreshScene();
            if (ViewportChanged != null) ViewportChanged(this, EventArgs.Empty);
        }

        public void FitToView()
        {
            _autoFit = true;
            double hostW = Math.Max(100.0, ActualWidth);
            double hostH = Math.Max(100.0, ActualHeight);

            Rect contentBounds = GetTargetContentBounds();
            double pad = 36.0;
            double availW = Math.Max(40.0, hostW - pad * 2.0);
            double availH = Math.Max(40.0, hostH - pad * 2.0);

            double scaleX = availW / Math.Max(1.0, contentBounds.Width);
            double scaleY = availH / Math.Max(1.0, contentBounds.Height);
            _zoomScale = Math.Max(0.1, Math.Min(3.0, Math.Min(scaleX, scaleY)));

            double scaledW = contentBounds.Width * _zoomScale;
            double scaledH = contentBounds.Height * _zoomScale;
            _panOffset = new Point(
                (hostW - scaledW) * 0.5 - contentBounds.X * _zoomScale,
                (hostH - scaledH) * 0.5 - contentBounds.Y * _zoomScale);

            RefreshScene();
            if (ViewportChanged != null) ViewportChanged(this, EventArgs.Empty);
        }

        private void CenterViewportInHost()
        {
            double hostW = Math.Max(100.0, ActualWidth);
            double hostH = Math.Max(100.0, ActualHeight);
            Rect contentBounds = GetTargetContentBounds();
            double scaledW = contentBounds.Width * _zoomScale;
            double scaledH = contentBounds.Height * _zoomScale;
            _panOffset = new Point(
                (hostW - scaledW) * 0.5 - contentBounds.X * _zoomScale,
                (hostH - scaledH) * 0.5 - contentBounds.Y * _zoomScale);
        }

        private Rect GetTargetContentBounds()
        {
            double vpW = _session != null && _session.Runtime != null ? _session.Runtime.ViewportWidth : 800.0;
            double vpH = _session != null && _session.Runtime != null ? _session.Runtime.ViewportHeight : 600.0;

            if (_session != null && _session.Runtime != null && _session.Runtime.Document != null)
            {
                var page = _session.Runtime.Document.GetActivePage();
                if (page != null && page.Layers != null && page.Layers.Count > 0)
                {
                    for (int i = 0; i < page.Layers.Count; i++)
                    {
                        var l = page.Layers[i];
                        if (l != null && l.Type == ElementType.Frame && l.Width > 0 && l.Height > 0)
                        {
                            return new Rect(l.X, l.Y, Math.Max(vpW > 0 ? vpW : l.Width, l.Width), Math.Max(vpH > 0 ? vpH : l.Height, l.Height));
                        }
                    }
                    Rect union = Rect.Empty;
                    for (int i = 0; i < page.Layers.Count; i++)
                    {
                        var l = page.Layers[i];
                        if (l != null) union.Union(l.GetBounds());
                    }
                    if (!union.IsEmpty && union.Width > 1 && union.Height > 1)
                    {
                        return new Rect(union.X, union.Y, Math.Max(union.Width, vpW), Math.Max(union.Height, vpH));
                    }
                }
            }
            return new Rect(0.0, 0.0, Math.Max(100.0, vpW), Math.Max(100.0, vpH));
        }

        private Rect GetVisibleCanvasRect()
        {
            double w = Math.Max(1.0, ActualWidth) / Math.Max(0.1, _zoomScale);
            double h = Math.Max(1.0, ActualHeight) / Math.Max(0.1, _zoomScale);
            double x = -_panOffset.X / Math.Max(0.1, _zoomScale);
            double y = -_panOffset.Y / Math.Max(0.1, _zoomScale);
            return new Rect(x - 100.0, y - 100.0, w + 200.0, h + 200.0);
        }

        private Point ScreenToCanvas(Point screenPt)
        {
            double z = Math.Max(0.01, _zoomScale);
            return new Point((screenPt.X - _panOffset.X) / z, (screenPt.Y - _panOffset.Y) / z);
        }

        private void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            Focus();
            Point pos = e.GetPosition(this);
            if (e.ChangedButton == MouseButton.Middle ||
                (e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space)))
            {
                _isPanning = true;
                _panStartScreen = pos;
                _panStartOffset = _panOffset;
                CaptureMouse();
                Cursor = Cursors.SizeAll;
                e.Handled = true;
                return;
            }

            if (e.ChangedButton == MouseButton.Left && _session != null)
            {
                Point canvasPt = ScreenToCanvas(pos);
                _session.DispatchCanvasPointerDown(_sceneGraph, canvasPt);
                RefreshScene();
                e.Handled = true;
            }
        }

        private void OnPreviewMouseMove(object sender, MouseEventArgs e)
        {
            Point pos = e.GetPosition(this);
            if (_isPanning)
            {
                _autoFit = false;
                _panOffset = new Point(
                    _panStartOffset.X + (pos.X - _panStartScreen.X),
                    _panStartOffset.Y + (pos.Y - _panStartScreen.Y));
                RefreshScene();
                return;
            }

            if (_session != null)
            {
                Point canvasPt = ScreenToCanvas(pos);
                _session.DispatchCanvasPointerMove(_sceneGraph, canvasPt);
                RefreshScene();
            }
        }

        private void OnPreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            Point pos = e.GetPosition(this);
            if (_isPanning)
            {
                _isPanning = false;
                if (IsMouseCaptured) ReleaseMouseCapture();
                Cursor = Cursors.Arrow;
                e.Handled = true;
                return;
            }

            if (e.ChangedButton == MouseButton.Left && _session != null)
            {
                Point canvasPt = ScreenToCanvas(pos);
                _session.DispatchCanvasPointerUp(_sceneGraph, canvasPt);
                RefreshScene();
                e.Handled = true;
            }
        }

        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control || true)
            {
                _autoFit = false;
                Point screenPt = e.GetPosition(this);
                Point beforeCanvas = ScreenToCanvas(screenPt);
                double factor = e.Delta > 0 ? 1.12 : (1.0 / 1.12);
                _zoomScale = Math.Max(0.1, Math.Min(6.0, _zoomScale * factor));
                _panOffset = new Point(
                    screenPt.X - beforeCanvas.X * _zoomScale,
                    screenPt.Y - beforeCanvas.Y * _zoomScale);
                RefreshScene();
                if (ViewportChanged != null) ViewportChanged(this, EventArgs.Empty);
                e.Handled = true;
            }
        }

        protected override int VisualChildrenCount
        {
            get { return _visuals.Count; }
        }

        protected override Visual GetVisualChild(int index)
        {
            return _visuals[index];
        }

        protected override void OnRender(DrawingContext dc)
        {
            var page = (_session != null && _session.Runtime != null && _session.Runtime.Document != null)
                ? _session.Runtime.Document.GetActivePage()
                : null;
            string bgHex = page != null && !string.IsNullOrEmpty(page.BackgroundColor) ? page.BackgroundColor : "#181A1E";
            var bgBrush = new SolidColorBrush(GpuRenderer.ParseHexColor(bgHex, 1.0));
            bgBrush.Freeze();
            dc.DrawRectangle(bgBrush, null, new Rect(0, 0, ActualWidth, ActualHeight));

            var mat = new Matrix();
            mat.Scale(_zoomScale, _zoomScale);
            mat.Translate(_panOffset.X, _panOffset.Y);
            _sceneGraph.RootVisual.Transform = new MatrixTransform(mat);

            double vpW = _session != null && _session.Runtime != null ? _session.Runtime.ViewportWidth : 800.0;
            double vpH = _session != null && _session.Runtime != null ? _session.Runtime.ViewportHeight : 600.0;
            Rect contentOrigin = GetTargetContentBounds();
            Rect vpRectScreen = new Rect(
                contentOrigin.X * _zoomScale + _panOffset.X,
                contentOrigin.Y * _zoomScale + _panOffset.Y,
                Math.Max(10.0, vpW * _zoomScale),
                Math.Max(10.0, vpH * _zoomScale));

            _sceneGraph.RootVisual.Clip = new RectangleGeometry(vpRectScreen);

            using (var cdc = _chromeVisual.RenderOpen())
            {
                var borderPen = new Pen(KerfBrand.MintBrush, 1.0);
                borderPen.DashStyle = new DashStyle(new double[] { 4, 4 }, 0);
                borderPen.Freeze();
                cdc.DrawRectangle(null, borderPen, vpRectScreen);
            }
        }
    }
}
