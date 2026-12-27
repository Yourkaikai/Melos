using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Components;

public sealed partial class GradFlowSurface
{
    private GradFlowMaterialSettings _material=GradFlowMaterialSettings.Aurora;
    private FrameworkElement? _pointerHost;
    private readonly MouseEventHandler _moveHandler;
    private bool _pointerAttached, _interactionAllowed;
    private Point3D _pointerTarget=new(.5,.5,0);
    internal GradFlowMaterialSettings Material=>_material;
    internal Point3D Lens=>_shader?.Pointer??new(.5,.5,0);
    private bool PointerNeedsFrame=>_interactionAllowed && _material.FollowPointer && !_material.Paused && _shader is not null &&
        ((Vector3D)(_shader.Pointer-_pointerTarget)).Length>.001;

    public void AttachPointer(FrameworkElement host)
    {
        DetachPointer(); _pointerHost=host;
        if(IsLoaded) AttachPointerEvents();
    }
    private void AttachPointerEvents()
    {
        if(_pointerAttached || _pointerHost is null) return;
        _pointerHost.AddHandler(Mouse.PreviewMouseMoveEvent,_moveHandler,true);
        _pointerHost.MouseLeave+=Pointer_Leave;
        _pointerAttached=true;
    }
    private void DetachPointer()
    {
        if(!_pointerAttached || _pointerHost is null) return;
        _pointerHost.RemoveHandler(Mouse.PreviewMouseMoveEvent,_moveHandler);
        _pointerHost.MouseLeave-=Pointer_Leave;
        _pointerAttached=false;
    }
    private void Pointer_Move(object sender,MouseEventArgs e)
    {
        var p=e.GetPosition(this);
        SetPointerTarget(p.X/Math.Max(ActualWidth,1),1-p.Y/Math.Max(ActualHeight,1),
            p.X>=0 && p.Y>=0 && p.X<=ActualWidth && p.Y<=ActualHeight);
    }
    private void Pointer_Leave(object sender,MouseEventArgs e)=>SetPointerTarget(.5,.5,false);
    internal void SetPointerTarget(double x,double y,bool inside)
    {
        if(!_material.FollowPointer || _material.Paused || !_interactionAllowed) return;
        _pointerTarget=new(Math.Clamp(x,0,1),Math.Clamp(y,0,1),inside?1:0);
        UpdateClock();
    }
    private void AdvancePointer(double seconds)
    {
        if(_shader is null) return;
        if(!_material.FollowPointer || !_interactionAllowed || _material.Paused)
        { _shader.Pointer=new(.5,.5,0); _pointerTarget=new(.5,.5,0); return; }
        double k=1-Math.Exp(-seconds*6);
        var current=_shader.Pointer;
        _shader.Pointer=new(current.X+(_pointerTarget.X-current.X)*k,current.Y+(_pointerTarget.Y-current.Y)*k,
            current.Z+(_pointerTarget.Z-current.Z)*k);
        if(!PointerNeedsFrame) _shader.Pointer=_pointerTarget;
    }
    internal string[] GetEffectiveHexColors()
    {
        static string Hex(Point3D p)=>$"#{Math.Clamp((int)Math.Round(p.X*255),0,255):X2}{Math.Clamp((int)Math.Round(p.Y*255),0,255):X2}{Math.Clamp((int)Math.Round(p.Z*255),0,255):X2}";
        if (_shader is null) return [_material.Color1, _material.Color2, _material.Color3];
        return [Hex((Point3D)_shader.GetAnimationBaseValue(GradFlowEffect.Color1Property)),
            Hex((Point3D)_shader.GetAnimationBaseValue(GradFlowEffect.Color2Property)),
            Hex((Point3D)_shader.GetAnimationBaseValue(GradFlowEffect.Color3Property))];
    }
    internal string BuildConfigurationJson()
    {
        var colors = _material.FollowArtwork ? GetEffectiveHexColors() : [_material.Color1, _material.Color2, _material.Color3];
        return JsonSerializer.Serialize(new {config=new {type=Theme.ToString().ToLowerInvariant(),
            color1=colors[0],color2=colors[1],color3=colors[2],speed=_material.Speed,scale=_material.Scale,noise=_material.Noise},
            interactive=_material.FollowPointer,paused=_material.Paused,followArtwork=_material.FollowArtwork},new JsonSerializerOptions {WriteIndented=true});
    }
    internal bool CanExportPng => _shader is not null && Theme != PlayerVisualTheme.Default && ActualWidth >= 1 && ActualHeight >= 1;

    internal bool ExportPng(string path)
    {
        if (!CanExportPng || _shader is not { } shader) return false;

        var frame = GradFlowReferenceRenderer.Render(Theme, shader, (int)Math.Ceiling(ActualWidth * 2),
            (int)Math.Ceiling(ActualHeight * 2), CurrentTime);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(frame));
        using var file = File.Create(path);
        encoder.Save(file);
        return true;
    }
}
