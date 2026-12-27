using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AFMediaBar.Classes.Interop;
using AFMediaBar.Classes.Utils;
using AFMediaBar.Resources;

namespace AFMediaBar.Views.Windows;

public partial class DesktopMusicCardWindow
{
    private Window? _zoomHost;
    private bool _zoomClosing;
    private void OpenTurntableZoom()
    {
        if (_isClosing || _isSeeking || _isResizing || _deck == null || _zoomHost!=null || IsCardPullActive || !IsVisible) return;
        var monitor = MonitorUtil.GetMonitor(new WindowInteropHelper(this).Handle);
        var area = monitor.workArea;
        double system = Math.Max(1, NativeMethods.GetDpiForSystem() / 96d);
        if (area.Width<100 || area.Height<100) return;
        var pane=_zoomDeck=new DeckFace(this,true);
        SyncAmbientMotionSubscription();
        pane.Clip=new RectangleGeometry(new Rect(0,0,pane.Width,pane.Height),18,18);
        var backdrop=new Grid { Background=Brushes.Transparent };
        var dim=new Border { Background=SystemParameters.HighContrast ? SystemColors.WindowBrush : new SolidColorBrush(Color.FromArgb(213,9,11,11)) };
        var hint=new TextBlock
        {
            Text=Translations.Get("Turntable.Close"), Foreground=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Brushes.Gainsboro, FontSize=13,
            HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Bottom,
            Margin=new Thickness(0,0,0,12), IsHitTestVisible=false
        };
        backdrop.Children.Add(dim);
        backdrop.Children.Add(pane);
        hint.SetResourceReference(TextBlock.TextProperty, "Loc.Turntable.Close");
        backdrop.Children.Add(hint);
        var back = new TextBlock
        {
            Text="⌄  "+Translations.Get("Settings.Preview.Collapse"), Foreground=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : Brushes.WhiteSmoke,
            FontSize=14, Padding=new Thickness(20,10,20,10), Cursor=Cursors.Hand, Background=Brushes.Transparent,
            HorizontalAlignment=HorizontalAlignment.Left, VerticalAlignment=VerticalAlignment.Top
        };
        back.MouseLeftButtonDown+=(_,e)=>{e.Handled=true;CloseTurntableZoom(true);};
        back.SetResourceReference(TextBlock.TextProperty, "Loc.Settings.Preview.Collapse");
        backdrop.Children.Add(back);
        var host=_zoomHost=new Window
        {
            Title="Melos",Owner=this, ShowInTaskbar=false, ShowActivated=!_isAutoSecondarySession, WindowStyle=WindowStyle.None,
            ResizeMode=ResizeMode.NoResize, AllowsTransparency=true, Background=Brushes.Transparent,
            Content=backdrop, WindowStartupLocation=WindowStartupLocation.Manual,
            Width=area.Width / Math.Max(1,monitor.dpiX / 96d), Height=area.Height / Math.Max(1,monitor.dpiY / 96d),
            Left=area.Left/system, Top=area.Top/system, Topmost=Topmost
        };
        if (_isAutoSecondarySession) WindowHelper.SetNoActivate(host);
        host.PreviewMouseWheel+=Window_PreviewMouseWheel;
        host.PreviewKeyDown+=(_,e)=>{
            if (e.Key is Key.Escape or Key.Z && !e.IsRepeat)
            {
                e.Handled=true;
                if (!pane.Cancel()) CloseTurntableZoom(true);
            }
            else Window_PreviewKeyDown(host,e);
        };
        dim.MouseLeftButtonDown+=(_,e)=>{e.Handled=true;CloseTurntableZoom(true);};
        host.Closed+=(_,_)=>{
            pane.Cancel();
            pane.DetachPress();
            _zoomHost=null;
            _zoomDeck=null;
        SyncAmbientMotionSubscription();
            _zoomClosing=false;
            if (!_isClosing)
            {
                CardRoot.Opacity=1;
                _deck?.UpdatePlayback(pane.Playhead);
            }
        };
        pane.UpdatePlayback(_deck.Playhead);
        host.Loaded+=(_,_)=>{
            if (_zoomHost!=host) return;
            if (!DesktopCardNativePlacement.Apply(new WindowInteropHelper(host).Handle, area))
            {
                CloseTurntableZoom();
                return;
            }
            host.UpdateLayout();
            ZoomMotion(true);
            if (_zoomHost != host) return;
            CardRoot.BeginAnimation(OpacityProperty,null);
            CardRoot.Opacity=0;
            if (!_isAutoSecondarySession) pane.Focus();
        };
        // Move the protected hidden HWND first, before covering or hiding the real deck.
        if (!DesktopCardNativePlacement.Apply(new WindowInteropHelper(host).EnsureHandle(), area))
        {
            CloseTurntableZoom();
            return;
        }
        host.Show();
    }

    private void ZoomMotion(bool open)
    {
        if (_zoomHost?.Content is not Grid root || _zoomDeck is not { } face) return;
        if (PresentationSource.FromVisual(root) is null || PresentationSource.FromVisual(CardDeck) is null)
        {
            CloseTurntableZoom();
            return;
        }
        Point pos, right;
        try
        {
            pos=root.PointFromScreen(CardDeck.PointToScreen(new Point(CardDeck.ActualWidth/2,CardDeck.ActualHeight/2)));
            right=root.PointFromScreen(CardDeck.PointToScreen(new Point(CardDeck.ActualWidth,CardDeck.ActualHeight)));
        }
        catch (InvalidOperationException) { CloseTurntableZoom(); return; }
        var dx=pos.X-root.ActualWidth/2;
        var dy=pos.Y-root.ActualHeight/2;
        double startX=(right.X-pos.X)/(face.Width/2), startY=(right.Y-pos.Y)/(face.Height/2);
        double scale=Math.Min(root.ActualWidth*.92/face.Width, root.ActualHeight*.82/face.Height);
        var group=new TransformGroup();
        var zoom=new ScaleTransform();
        var move=new TranslateTransform();
        group.Children.Add(zoom);
        group.Children.Add(move);
        face.RenderTransformOrigin=new Point(.5,.5);
        var current=face.RenderTransform.Value;
        face.RenderTransform=group;
        var duration=TimeSpan.FromMilliseconds(!DesktopMotion.UseDecorativeEffects?1:open?484:359);
        DoubleAnimation Motion(double start,double end) => new(start,end,duration)
            { EasingFunction=new CubicEase { EasingMode=EasingMode.EaseInOut } };
        zoom.BeginAnimation(ScaleTransform.ScaleXProperty,Motion(open?startX:current.M11,open?scale:startX));
        zoom.BeginAnimation(ScaleTransform.ScaleYProperty,Motion(open?startY:current.M22,open?scale:startY));
        move.BeginAnimation(TranslateTransform.XProperty,Motion(open?dx:current.OffsetX,open?0:dx));
        move.BeginAnimation(TranslateTransform.YProperty,Motion(open?dy:current.OffsetY,open?0:dy));
        var fade=Motion(open?0:root.Children[0].Opacity,open?1:0);
        if(!open)fade.Completed+=(_,_)=>{if (_zoomDeck==face) CloseTurntableZoom();};
        root.Children[0].BeginAnimation(OpacityProperty,fade);
        foreach (int index in new[] {2,3})
            root.Children[index].BeginAnimation(OpacityProperty,Motion(open?0:root.Children[index].Opacity,open?1:0));
    }

    private void CloseTurntableZoom(bool animate=false)
    {
        if (_zoomHost==null) return;
        if (!animate || !IsVisible || !_zoomHost.IsLoaded)
        {
            _zoomHost.Close();
            return;
        }
        if (_zoomClosing) return;
        _zoomClosing=true;
        _zoomDeck?.Cancel();
        ZoomMotion(false);
    }
}
