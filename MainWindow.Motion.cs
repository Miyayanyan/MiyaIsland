using System.Windows;
using System.Windows.Media;
using MiyaMotion;

namespace MiyaIsland;

public partial class MainWindow
{
    private readonly Axis _bodyMotion = new(), _bodyOptics = new(), _bodyReveal = new();
    private readonly Flow _bodyFlow = new();
    private readonly Contact _bodyContact = new();
    private readonly StreamGeometry _bodyClip = new();
    private FrameLoop? _bodyClock;
    private double _bodyBias;

    private void StopMotion02()
    {
        _bodyClock?.Stop();
        _bodyFlow.Reset();
        _bodyOptics.Snap(0);
        if (IslandBorder?.Clip == _bodyClip) _cachedClipW = -1;
    }

    private bool TryMotion02(IslandShape target, bool expanding)
    {
        // Silk scroll, reminders, greetings and compact shapes own their geometry.
        if (IsTopDocked || _morphUseSilkScroll || _activeReminder != null || _greetingVisible ||
            target != (expanding ? ExpandedShape : CollapsedShape)) return false;
        if (_bodyClock?.Running != true)
        {
            if (_currentShape != (expanding ? CollapsedShape : ExpandedShape)) return false;
            _bodyMotion.Snap(expanding ? 0 : 1);
            _bodyReveal.Snap(ExpandedContent.Opacity);
            var point = System.Windows.Input.Mouse.GetPosition(IslandHost);
            _bodyBias = IslandHost.IsMouseOver ? Dynamics.Signed(2*point.X/_currentShape.Width-1) : 0;
            if (_bodyClock == null)
            {
                _bodyClock = new FrameLoop(null);
                _bodyClock.Add(AdvanceMotion02);
            }
        }
        _bodyMotion.Aim(expanding ? 1 : 0);
        _bodyReveal.Aim(_bodyMotion.Target);
        ExpandedContent.IsHitTestVisible = expanding;
        HeaderContent.IsHitTestVisible = !expanding;
        _bodyClock.Wake();
        return true;
    }

    private bool AdvanceMotion02(double dt)
    {
        if (IsTopDocked || _appearance.ReduceMotion || _appearance.QuietMode || !IsVisible)
        {
            SnapIslandShape();
            return false;
        }
        var tune = Host.tune;
        bool open = _bodyMotion.Target == 1;
        _bodyFlow.Follow(_bodyMotion, dt, open ? Tokens.Expand : Tokens.Fold,
            Math.Max(.75,tune.Damping + .18*(1-tune.Rebound)-.065),1,Dynamics.IslandSpeed,tune);
        _bodyReveal.Step(dt,open ? 234 : 100,1);
        _bodyOptics.Aim(Tokens.Unit(_bodyFlow.State.Energy));
        _bodyOptics.Step(dt,92+48*tune.Inertia,1);
        bool active = _bodyMotion.Active || _bodyFlow.Active || _bodyReveal.Active || _bodyOptics.Active;
        double x = _bodyMotion.X;
        var shell = Outline.Island(x,_bodyFlow.State,_bodyBias,_bodyContact,tune,
            CollapsedWidth,CollapsedHeight,CollapsedShape.Radius,ExpandedWidth,ExpandedHeight,ExpandedRadius);
        _morphing = active;
        if (!active) _cachedClipW = -1;
        SetIslandShape(active ? new IslandShape(shell.Right-shell.Left,shell.Bottom-shell.Top,
            Lerp(CollapsedShape.Radius,ExpandedRadius,x)) : _shapeTo);
        if (active)
        {
            _bodyClip.Write(shell);
            _bodyClip.Transform = new TranslateTransform(-shell.Left,-shell.Top);
            IslandBorder.Clip = _bodyClip;
        }
        ExpandedContent.Opacity = Tokens.Unit(_bodyReveal.X);
        HeaderContent.Opacity = 1 - ExpandedContent.Opacity;
        if(!active) UpdateInteractionPerformancePause();
        return active;
    }
}
