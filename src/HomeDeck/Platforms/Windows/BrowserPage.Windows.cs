#if WINDOWS
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Microsoft.Maui.Platform;
using Microsoft.Maui.Storage;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace HomeDeck.Views;

/// <summary>
/// Windows title-bar integration: the page's back button + profile pill move
/// INTO the OS caption as a real TitleBar, so the caption row genuinely is our
/// header (single row — no framework row above, no in-page row below). Drag
/// works everywhere on the bar except the back button, the pill, the reload
/// icon, and the caption-button reserve on the right.
/// If anything here throws, the page simply keeps its normal look.
/// </summary>
public partial class BrowserPage
{
    MauiWinUIWindow? _win;
    Microsoft.Maui.Controls.TitleBar? _winBar;
    bool _fullscreen;
    Grid? _fsBtn;

    partial void SetupCustomTitleBar()
    {
        try
        {
            if (Window?.Handler?.PlatformView is not MauiWinUIWindow win) return;
            _win = win;
            var bar = win.AppWindow.TitleBar;
            bar.ExtendsContentIntoTitleBar = true;
            var transparent = Windows.UI.Color.FromArgb(0, 0, 0, 0);
            bar.ButtonBackgroundColor = transparent;
            bar.ButtonInactiveBackgroundColor = transparent;
            bar.ButtonForegroundColor = Windows.UI.Color.FromArgb(255, 242, 237, 232);
            bar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(120, 242, 237, 232);
            EnsureWindowTitleBar();
            UpdateDragRects();
            win.SizeChanged -= OnWinSizeChanged;
            win.SizeChanged += OnWinSizeChanged;
        }
        catch { /* keep the normal title bar */ }
    }

    /// <summary>Build the real caption content once (back + pill, moved out of
    /// the in-page grid) and install it as the window's title bar, replacing
    /// MAUI's default icon + title + framework back. Android is untouched: it
    /// keeps hiding the grid and moving the same views into its toolbar.</summary>
    void EnsureWindowTitleBar()
    {
        try
        {
            if (Window == null) return;
            if (_winBar == null)
            {
                TitleBar.Children.Remove(BackBtn);
                TitleBar.Children.Remove(Pill);
                TitleBar.Children.Remove(ReloadBtn);
                TitleBar.IsVisible = false;
                // Caption layout = mock inner state: pill hugs the back
                // button on the left (never centered), and the back loses
                // its button box entirely (transparent, borderless).
                Pill.HorizontalOptions = LayoutOptions.Start;
                BackBtn.BorderWidth = 0;
                BackBtn.BackgroundColor = Colors.Transparent;
                _fsBtn = FullscreenBox();
                _fsBtn.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(ToggleFullscreen) });
                // Collapse the now-empty in-page row so no dead band sits
                // under the caption (the real bar lives in the title zone).
                if (TitleBar.Parent is Grid outer && outer.RowDefinitions.Count > 0)
                    outer.RowDefinitions[0].Height = Microsoft.Maui.GridLength.Auto;
                // TitleBar only takes a single Content view (no LeadingView /
                // TrailingView in this SDK), so wrap back + pill + reload +
                // fullscreen + spacer in a 5-column grid that mirrors the
                // in-page layout. The fullscreen box sits immediately left
                // of the OS min/max/close reserve: [fs][min][max][close].
                var spacer = new BoxView
                {
                    WidthRequest = 140,
                    Color = Colors.Transparent,
                };
                var barGrid = new Grid
                {
                    ColumnDefinitions =
                    {
                        new ColumnDefinition { Width = new Microsoft.Maui.GridLength(40) },
                        new ColumnDefinition { Width = Microsoft.Maui.GridLength.Auto },
                        new ColumnDefinition { Width = new Microsoft.Maui.GridLength(40) },
                        new ColumnDefinition { Width = new Microsoft.Maui.GridLength(40) },
                        new ColumnDefinition { Width = Microsoft.Maui.GridLength.Star },
                    },
                };
                barGrid.Children.Add(BackBtn);
                barGrid.Children.Add(Pill);
                barGrid.Children.Add(ReloadBtn);
                barGrid.Children.Add(_fsBtn);
                barGrid.Children.Add(spacer);
                Grid.SetColumn(BackBtn, 0);
                Grid.SetColumn(Pill, 1);
                Grid.SetColumn(ReloadBtn, 2);
                Grid.SetColumn(_fsBtn, 3);
                Grid.SetColumn(spacer, 4);
                _winBar = new Microsoft.Maui.Controls.TitleBar
                {
                    HeightRequest = 40,
                    BackgroundColor = Color.FromArgb("#000000"),
                    Content = barGrid,
                };
            }
            Window.TitleBar = _winBar;
        }
        catch { }
    }

    partial void ResetTitleBar()
    {
        try
        {
            // Leaving the page drops fullscreen (the caption button lives
            // on this page's bar; a fullscreen launcher would strand the
            // user with no visible exit). The bar grid + button view
            // persist on _winBar and are reattached on next ensure.
            try
            {
                if (_fullscreen && _win != null)
                {
                    _win.AppWindow.SetPresenter(AppWindowPresenterKind.Default);
                    _fullscreen = false;
                }
            }
            catch { _fullscreen = false; }
            if (_win != null)
            {
                _win.SizeChanged -= OnWinSizeChanged;
                _win = null;
            }
            // Stay extended and keep a placeholder caption: the launcher sets
            // its own dot header on appearing. Never restore the framework
            // default here — that is what painted the extra strip + white
            // caption when navigating back.
            if (Window != null)
                Window.TitleBar = new Microsoft.Maui.Controls.TitleBar();
        }
        catch { }
    }

    /// <summary>Fullscreen caption box (Windows-only batch): a 40px icon
    /// box mirroring the reload icon's look, sitting immediately left of
    /// the OS min/max/close reserve. Excluded from the drag rects with
    /// the reload box. Never throws.</summary>
    static Grid FullscreenBox()
    {
        try
        {
            var path = new Microsoft.Maui.Controls.Shapes.Path
            {
                Data = (Microsoft.Maui.Controls.Shapes.Geometry)new Microsoft.Maui.Controls.Shapes.PathGeometryConverter().ConvertFromInvariantString("M4 9V4h5M15 4h5v5M20 15v5h-5M9 20H4v-5"),
                Stroke = new SolidColorBrush((Color)Microsoft.Maui.Controls.Application.Current!.Resources["HdDim"]),
                StrokeThickness = 1.8,
                StrokeLineCap = Microsoft.Maui.Controls.Shapes.PenLineCap.Round,
                StrokeLineJoin = Microsoft.Maui.Controls.Shapes.PenLineJoin.Round,
                Fill = new SolidColorBrush(Colors.Transparent),
                Aspect = Stretch.Uniform,
                WidthRequest = 16,
                HeightRequest = 16,
                HorizontalOptions = LayoutOptions.Center,
                VerticalOptions = LayoutOptions.Center,
            };
            return new Grid
            {
                WidthRequest = 40,
                VerticalOptions = LayoutOptions.FillAndExpand,
                HorizontalOptions = LayoutOptions.Center,
                Children = { path },
            };
        }
        catch { return new Grid { WidthRequest = 40 }; }
    }

    /// <summary>Enter/exit true fullscreen (taskbar + caption gone — not
    /// maximize). Re-flag the page on every transition: a navigation wipes
    /// JS state, and the page's Esc listener needs window.__hdFs to offer
    /// the web-focus exit path. Never throws.</summary>
    void ToggleFullscreen()
    {
        try
        {
            if (_win == null) return;
            _fullscreen = !_fullscreen;
            try { _win.AppWindow.SetPresenter(_fullscreen ? AppWindowPresenterKind.FullScreen : AppWindowPresenterKind.Default); }
            catch { _fullscreen = !_fullscreen; return; }
            SyncFsFlag();
            if (_fullscreen && Preferences.Get("hd.fsHint", true))
            {
                Preferences.Set("hd.fsHint", false);
                _ = DisplayAlert("Fullscreen", "Press Esc to exit fullscreen.", "OK");
            }
        }
        catch { }
    }

    /// <summary>Exit fullscreen if active (bridge method + chrome Esc
    /// share this). Reports whether it did. Never throws.</summary>
    bool ExitFullscreenIfActive()
    {
        try
        {
            if (!_fullscreen || _win == null) return false;
            ToggleFullscreen();
            return _fullscreen == false;
        }
        catch { return false; }
    }

    /// <summary>Re-assert the page's fullscreen flag (call after each
    /// navigation while fullscreen — new documents start undefined).
    /// Never throws.</summary>
    void SyncFsFlag()
    {
        try { _ = Web.EvaluateJavaScriptAsync("window.__hdFs=" + (_fullscreen ? "true" : "false")); } catch { }
    }

    /// <summary>OS folder picker for the storage-root move (Windows-only
    /// setting). HWND-parented so the dialog modals over the app, not the
    /// taskbar. Returns the picked path or null. Never throws.</summary>
    private partial async Task<string?> PickRootFolderAsync()
    {
        try
        {
            var picker = new Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            picker.SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder;
            var hwnd = _win != null ? _win.WindowHandle : System.IntPtr.Zero;
            if (hwnd == System.IntPtr.Zero) return null;
            WinRT.Interop.InitializeWithWindow.Initialize(picker, hwnd);
            var folder = await picker.PickSingleFolderAsync();
            return folder?.Path;
        }
        catch { return null; }
    }

    void OnWinSizeChanged(object sender, Microsoft.UI.Xaml.WindowSizeChangedEventArgs e)
        => UpdateDragRects();

    void UpdateDragRects()
    {
        try
        {
            if (_win == null || _winBar == null) return;
            if (_winBar.Handler?.PlatformView is not FrameworkElement root) return;
            double scale = root.XamlRoot?.RasterizationScale ?? 1.0;
            if (scale <= 0) scale = 1.0;

            var content = (FrameworkElement)_win.Content;
            var bar = ToPx(_winBar, content, scale);
            if (bar.Width <= 0 || bar.Height <= 0) return;
            var back = ToPx(BackBtn, content, scale);
            var pill = ToPx(Pill, content, scale);
            var reload = ToPx(ReloadBtn, content, scale);
            var fs = _fsBtn != null ? ToPx(_fsBtn, content, scale) : new Windows.Foundation.Rect();

            // Right-side reserve for the OS caption buttons (~3x46 logical px).
            double reserve = 140 * scale;
            double reserveX = bar.X + bar.Width - reserve;

            var rects = new System.Collections.Generic.List<RectInt32>();
            AddRect(rects, bar.X, bar.Y, back.X - bar.X, bar.Height);
            AddRect(rects, back.X + back.Width, bar.Y,
                pill.X - (back.X + back.Width), bar.Height);
            AddRect(rects, pill.X + pill.Width, bar.Y,
                reload.X - (pill.X + pill.Width), bar.Height);
            if (fs.Width > 0)
            {
                AddRect(rects, reload.X + reload.Width, bar.Y,
                    fs.X - (reload.X + reload.Width), bar.Height);
                AddRect(rects, fs.X + fs.Width, bar.Y,
                    reserveX - (fs.X + fs.Width), bar.Height);
            }
            else
            {
                AddRect(rects, reload.X + reload.Width, bar.Y,
                    reserveX - (reload.X + reload.Width), bar.Height);
            }
            _win.AppWindow.TitleBar.SetDragRectangles(rects.ToArray());
        }
        catch { /* window stays usable, just not draggable by the bar */ }
    }

    static Windows.Foundation.Rect ToPx(
        Microsoft.Maui.Controls.View view, FrameworkElement relativeTo, double scale)
    {
        if (view.Handler?.PlatformView is not FrameworkElement fe || fe.ActualWidth <= 0)
            return new Windows.Foundation.Rect();
        var t = fe.TransformToVisual(relativeTo);
        var r = t.TransformBounds(new Windows.Foundation.Rect(0, 0, fe.ActualWidth, fe.ActualHeight));
        return new Windows.Foundation.Rect(r.X * scale, r.Y * scale, r.Width * scale, r.Height * scale);
    }

    static void AddRect(System.Collections.Generic.List<RectInt32> rects,
        double x, double y, double w, double h)
    {
        if (w <= 0 || h <= 0) return;
        rects.Add(new RectInt32((int)x, (int)y, (int)w, (int)h));
    }
}
#endif
