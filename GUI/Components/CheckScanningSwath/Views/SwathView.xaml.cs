using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SkiaSharp;
using CheckScanningSwath.Models;
using CheckScanningSwath.ViewModels;

namespace CheckScanningSwath.Views
{
    public partial class SwathView : UserControl
    {
        private bool _isPanning;
        private Point _lastPanPoint;
        private bool _isDoubleClick;
        private DispatcherTimer _doubleClickTimer;
        private DispatcherTimer _renderDebounceTimer;
        private SwathViewModel? _vm;

        /// <summary>Container DIP dimensions (natural WPF layout units).</summary>
        private (int w, int h) GetContainerSize()
        {
            int w = (int)(SwathCanvasContainer.ActualWidth > 0 ? SwathCanvasContainer.ActualWidth : 800);
            int h = (int)(SwathCanvasContainer.ActualHeight > 0 ? SwathCanvasContainer.ActualHeight : 600);
            return (w, h);
        }

        public SwathView()
        {
            InitializeComponent();
            // Subscribe BEFORE setting DataContext — the event fires synchronously
            // on assignment, and the handler populates _vm / RenderRequested subscription.
            DataContextChanged += OnDataContextChanged;
            SwathCanvasRoot.IsVisibleChanged += OnCanvasRootVisibleChanged;
            // Trigger re-render on container resize (e.g. window maximize/restore) with debounce.
            _renderDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            _renderDebounceTimer.Tick += (s, e) =>
            {
                _renderDebounceTimer.Stop();
                OnPanelRenderRequested();
            };
            SwathCanvasContainer.SizeChanged += OnCanvasContainerSizeChanged;

            // Manually set DataContext to bypass Prism AutoWireViewModel ALC issue.
            DataContext = new SwathViewModel();
            _doubleClickTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
            _doubleClickTimer.Tick += (s, e) =>
            {
                _isDoubleClick = false;
                _doubleClickTimer.Stop();
            };
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            System.IO.File.AppendAllText(@"C:\BFI_Obj\_swath_diag.txt",
                $"DataContextChanged: old={e.OldValue?.GetType().Name ?? "null"}, new={e.NewValue?.GetType().Name ?? "null"}, isVM={e.NewValue is SwathViewModel} at {DateTime.Now:HH:mm:ss.fff}\n");
            if (_vm != null)
            {
                _vm.RenderRequested -= OnPanelRenderRequested;
                _vm.SearchMatchNavigated -= OnSearchMatchNavigated;
                _vm.PropertyChanged -= OnVmPropertyChanged;
                System.IO.File.AppendAllText(@"C:\BFI_Obj\_swath_diag.txt",
                    $"  Unsubscribed old VM RenderRequested\n");
            }
            _vm = e.NewValue as SwathViewModel;
            if (_vm != null)
            {
                _vm.RenderRequested += OnPanelRenderRequested;
                _vm.SearchMatchNavigated += OnSearchMatchNavigated;
                _vm.PropertyChanged += OnVmPropertyChanged;
                _vm.Initialize();
                System.IO.File.AppendAllText(@"C:\BFI_Obj\_swath_diag.txt",
                    $"  Subscribed new VM RenderRequested + PropertyChanged\n");
            }
            else
            {
                System.IO.File.AppendAllText(@"C:\BFI_Obj\_swath_diag.txt",
                    $"  New DataContext is NOT UserControl1ViewModel — SKIPPED subscribe\n");
            }
        }

        /// <summary>Syncs ColumnDefinition width when PanelVisible or PanelWidth changes.</summary>
        private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_vm == null) return;
            if (e.PropertyName == nameof(SwathViewModel.PanelVisible))
            {
                SidePanelColumn.Width = _vm.PanelVisible == Visibility.Visible
                    ? new GridLength(_vm.PanelWidth)
                    : new GridLength(0);
            }
            else if (e.PropertyName == nameof(SwathViewModel.BitmapSource))
            {
                // Image binding auto-updates via WPF; nothing to do here
            }
        }

        /// <summary>Re-render from panel update (canvas already visible &amp; sized).</summary>
        private void OnPanelRenderRequested()
        {
            if (_vm == null) return;
            if (_vm.CanvasVisible != Visibility.Visible) return;
            var (w, h) = GetContainerSize();
            _vm.RequestRender(w, h);
        }

        /// <summary>Scroll &amp; select the current search match in PanelTextarea.</summary>
        private void OnSearchMatchNavigated(int start, int end)
        {
            if (PanelTextarea == null) return;
            Keyboard.Focus(PanelTextarea);
            PanelTextarea.Select(start, end - start);
            var lineIndex = PanelTextarea.GetLineIndexFromCharacterIndex(start);
            if (lineIndex >= 0)
                PanelTextarea.ScrollToLine(lineIndex);
        }

        /// <summary>
        /// When Canvas grid becomes visible, render after layout completes.
        /// IsVisibleChanged fires after the Grid has been measured &amp; arranged,
        /// so ActualWidth/ActualHeight are reliable (unlike Dispatcher timing tricks).
        /// Uses DispatcherPriority.Background to double-guarantee layout is done.
        /// </summary>
        private void OnCanvasRootVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!(bool)e.NewValue || _vm == null) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_vm == null || _vm.CanvasVisible != Visibility.Visible) return;
                var (w, h) = GetContainerSize();
                _vm.RequestRender(w, h);
            }), DispatcherPriority.Background);
        }

        /// <summary>Re-render on container resize (debounced) to match Image to new container dimensions.</summary>
        private void OnCanvasContainerSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_vm == null || _vm.CanvasVisible != Visibility.Visible) return;
            // Skip negligible size changes (< 10 DIPs) to avoid unnecessary re-renders
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) < 10 &&
                Math.Abs(e.NewSize.Height - e.PreviousSize.Height) < 10) return;
            System.IO.File.AppendAllText(@"C:\BFI_Obj\_swath_diag.txt",
                $"Container SizeChanged: {e.PreviousSize.Width:F1}x{e.PreviousSize.Height:F1} → {e.NewSize.Width:F1}x{e.NewSize.Height:F1} at {DateTime.Now:HH:mm:ss.fff}\n");
            _renderDebounceTimer.Stop();
            _renderDebounceTimer.Start();
        }

        // =============================================
        // CANVAS MOUSE EVENTS
        // =============================================
        private void Canvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (_isDoubleClick)
            {
                var vm = DataContext as SwathViewModel;
                if (vm == null) return;

                if (vm.BitmapSource?.Bitmap == null) return;

                var (w, h) = GetContainerSize();
                vm.HandleCanvasDoubleClick(w, h);

                _isDoubleClick = false;
                _doubleClickTimer.Stop();
                return;
            }

            _isDoubleClick = true;
            _doubleClickTimer.Start();
            _isPanning = true;
            _lastPanPoint = e.GetPosition(SwathImage);
            SwathImage.CaptureMouse();
        }

        private void Canvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (!_isPanning) return;
            var vm = DataContext as SwathViewModel;
            if (vm == null) return;
            var pos = e.GetPosition(SwathImage);
            var dx = pos.X - _lastPanPoint.X;
            var dy = pos.Y - _lastPanPoint.Y;
            _lastPanPoint = pos;
            var (w, h) = GetContainerSize();
            vm.HandleCanvasPan(w, h, dx, dy);
        }

        private void Canvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            _isPanning = false;
            SwathImage.ReleaseMouseCapture();
        }

        private void Canvas_MouseWheel(object sender, MouseWheelEventArgs e)
        {
            var vm = DataContext as SwathViewModel;
            if (vm == null) return;
            var pos = e.GetPosition(SwathImage);
            var (w, h) = GetContainerSize();
            vm.HandleCanvasWheel(w, h, pos.X, pos.Y, e.Delta);
            e.Handled = true;
        }

        // =============================================
        // HISTORY ITEM CLICK -> LOAD
        // =============================================
        private void HistoryItem_Click(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement fe || fe.Tag is not SwathHistoryRecord record) return;
            var vm = DataContext as SwathViewModel;
            vm?.LoadFromHistoryCommand.Execute(record);
        }

        // =============================================
        // RENAME MODAL: Enter = OK, Escape = Cancel
        // =============================================
        private void RenameInput_KeyDown(object sender, KeyEventArgs e)
        {
            var vm = DataContext as SwathViewModel;
            if (vm == null) return;

            if (e.Key == Key.Enter)
                vm.ConfirmRenameCommand.Execute(null);
            else if (e.Key == Key.Escape)
                vm.CancelRenameCommand.Execute(null);
        }

        // =============================================
        // PANEL TEXTAREA: Enter/Shift+Enter nav search
        // =============================================
        private void PanelTextarea_KeyDown(object sender, KeyEventArgs e)
        {
            var vm = DataContext as SwathViewModel;
            if (vm == null) return;

            // When search has matches and focus is in the JSON textarea,
            // Enter navigates to next match
            if (e.Key == Key.Enter)
            {
                var match = vm.GetCurrentSearchMatch();
                if (match.HasValue)
                {
                    e.Handled = true;
                    if (Keyboard.Modifiers == ModifierKeys.Shift)
                        vm.PanelSearchPrevCommand.Execute(null);
                    else
                        vm.PanelSearchNextCommand.Execute(null);
                }
            }
        }

        // =============================================
        // PANEL SEARCH INPUT: Enter/Shift+Enter nav
        // =============================================
        private void PanelSearchInput_KeyDown(object sender, KeyEventArgs e)
        {
            var vm = DataContext as SwathViewModel;
            if (vm == null) return;

            if (e.Key == Key.Enter)
            {
                var match = vm.GetCurrentSearchMatch();
                if (match.HasValue)
                {
                    e.Handled = true;
                    if (Keyboard.Modifiers == ModifierKeys.Shift)
                        vm.PanelSearchPrevCommand.Execute(null);
                    else
                        vm.PanelSearchNextCommand.Execute(null);
                }
            }
        }

        // =============================================
        // PANEL CLOSE / TOGGLE — Commands handled via VM binding
        // =============================================

        /// <summary>Save the dragged panel width so it persists across close/reopen.</summary>
        private void PanelSplitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            if (_vm == null) return;
            double w = SidePanelColumn.Width.Value;
            if (w > 0) _vm.PanelWidth = w;
        }

    }

    // =================================================
    // CONVERTERS
    // =================================================

    /// <summary>
    /// Converts WriteableBitmapAdapter (which holds SKBitmap) to WPF BitmapSource.
    /// </summary>
    public class BitmapToImageSourceConverter : System.Windows.Data.IValueConverter
    {
        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            try
            {
                if (value == null)
                {
                    System.IO.File.AppendAllText(@"C:\BFI_Obj\_swath_diag.txt",
                        $"Converter called with null value at {DateTime.Now:HH:mm:ss.fff}\n");
                    return null;
                }
                if (value is not WriteableBitmapAdapter adapter)
                {
                    System.IO.File.AppendAllText(@"C:\BFI_Obj\_swath_diag.txt",
                        $"Converter called with wrong type: {value.GetType().FullName} at {DateTime.Now:HH:mm:ss.fff}\n");
                    return null;
                }
                if (adapter.Bitmap == null)
                {
                    System.IO.File.AppendAllText(@"C:\BFI_Obj\_swath_diag.txt",
                        $"Converter: adapter.Bitmap is null at {DateTime.Now:HH:mm:ss.fff}\n");
                    return null;
                }

                var skBmp = adapter.Bitmap;
                var ptr = skBmp.GetPixels();
                var size = skBmp.RowBytes * skBmp.Height;

                // Use 96 DPI so Image with Stretch="None" maps SKBitmap pixels 1:1 to WPF DIPs.
                // This avoids ALL system DPI scaling — let WPF handle DIP→physical internally.
                double dpiX = 96, dpiY = 96;
                var bmp = System.Windows.Media.Imaging.BitmapSource.Create(
                    skBmp.Width, skBmp.Height, dpiX, dpiY,
                    System.Windows.Media.PixelFormats.Bgra32, null, ptr, size, skBmp.RowBytes);

                bmp.Freeze();
                System.IO.File.AppendAllText(@"C:\BFI_Obj\_swath_diag.txt",
                    $"Converter OK: {skBmp.Width}x{skBmp.Height} → BitmapSource at {DateTime.Now:HH:mm:ss.fff}\n");
                return bmp;
            }
            catch (Exception ex)
            {
                System.IO.File.AppendAllText(@"C:\BFI_Obj\_swath_diag.txt",
                    $"Converter FAILED: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace}\n");
                return null;
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Converts feedback type string ("success" / "error") to brush color.
    /// </summary>
    public class FeedbackColorConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var type = value as string;
            return new SolidColorBrush(type switch
            {
                "success" => Color.FromRgb(0x3F, 0xB9, 0x50),
                "error" => Color.FromRgb(0xF8, 0x51, 0x49),
                _ => Color.FromRgb(0x8B, 0x92, 0xA0)
            });
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Converts Visibility to GridLength: Visible → fixed width, Collapsed → 0.
    /// </summary>
    public class BoolToGridLengthConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var visible = value is Visibility v && v == Visibility.Visible;
            double width = 320;
            if (parameter is string s && double.TryParse(s, out var p)) width = p;
            return new GridLength(visible ? width : 0);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Converts a non-null non-empty string to Visible, empty/null to Collapsed.
    /// Replaces BooleanToVisibilityConverter for string-bound feedback visibility.
    /// </summary>
    public class NotEmptyToVisibilityConverter : System.Windows.Data.IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return !string.IsNullOrEmpty(value as string) ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
