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
    private readonly TranslateTransform _bodyOffset = new();
    private FrameLoop? _bodyClock;
    private readonly Axis _bodyBias = new();

    private readonly FrameLoop _pressClock = new();
    private Geometry? _restClip;

    // Keep the host, mouse capture and snap coordinates fixed until release.
    private void PressHeader02()
    {
        if (!IslandHost.IsMouseCaptured || IsTopDocked || _morphing || _barResizing || _currentShape != NormalBarShape ||
            !_appearance.CanAnimateMicroInteractions()) return;
        _restClip = IslandBorder.Clip;
        _bodyBias.Aim(Dynamics.Signed(2 * System.Windows.Input.Mouse.GetPosition(IslandHost).X / NormalBarWidth - 1));
        _bodyContact.Set(true);
        _pressClock.Wake();
    }

    private bool AdvanceHeader02(double dt)
    {
        if (!IslandHost.IsMouseCaptured || _islandDragMoved || _barResizing || IsTopDocked || !_appearance.CanAnimateMicroInteractions())
        {
            ReleaseHeader02();
            return false;
        }
        _bodyContact.Step(dt, Host.tune);
        _bodyBias.Step(dt, 92, 1);
        var shape = Outline.Island(0, default, _bodyBias.X, _bodyContact, Host.tune,
            NormalBarWidth, CollapsedHeight, NormalBarShape.Radius);
        _bodyClip.Write(shape);
        _bodyOffset.X = NormalBarWidth / 2 - 288;
        _bodyOffset.Y = -20;
        _bodyClip.Transform = _bodyOffset;
        IslandBorder.Clip = _bodyClip;
        return _bodyContact.Active || _bodyBias.Active;
    }

    private void ReleaseHeader02(bool carry = false)
    {
        if (!_bodyContact.Held) return;
        _pressClock.Stop();
        if (IslandBorder.Clip == _bodyClip) IslandBorder.Clip = _restClip;
        _restClip = null;
        if (carry) _bodyContact.Set(false);
        else _bodyContact.Reset();
    }

    private void StopMotion02()
    {
        ReleaseHeader02();
        _bodyContact.Reset();
        _bodyClock?.Stop();
        _bodyFlow.Reset();
        _bodyOptics.Snap(0);
        if (IslandBorder?.Clip == _bodyClip) _cachedClipW = -1;
    }

    private bool TryMotion02(IslandShape target, bool expanding)
    {
        // Silk scroll, reminders, greetings and compact shapes own their geometry.
        if (IsTopDocked || _morphUseSilkScroll || _activeReminder != null || _greetingVisible ||
            target != (expanding ? ExpandedShape : NormalBarShape)) return false;
        if (_bodyClock?.Running != true)
        {
            if (_currentShape != (expanding ? NormalBarShape : ExpandedShape)) return false;
            _bodyMotion.Snap(expanding ? 0 : 1);
            _bodyReveal.Snap(ExpandedContent.Opacity);
            var point = System.Windows.Input.Mouse.GetPosition(IslandHost);
            if (!_bodyContact.Active) _bodyBias.Aim(IslandHost.IsMouseOver ? Dynamics.Signed(2*point.X/_currentShape.Width-1) : 0);
            if (_bodyClock == null)
            {
                _bodyClock = new FrameLoop();
                _bodyClock.Add(AdvanceMotion02);
            }
        }
        ReleaseHeader02(true);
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
        _bodyContact.Step(dt, tune);
        _bodyBias.Step(dt, 92, 1);
        bool open = _bodyMotion.Target == 1;
        _bodyFlow.Follow(_bodyMotion, dt, open ? Tokens.Expand : Tokens.Fold,
            Math.Max(.75,tune.Damping + .18*(1-tune.Rebound)-.065),1,Dynamics.IslandSpeed,tune);
        _bodyReveal.Step(dt,open ? 234 : 100,1);
        _bodyOptics.Aim(Tokens.Unit(_bodyFlow.State.Energy + .65 * _bodyContact.Depth));
        _bodyOptics.Step(dt,92+48*tune.Inertia,1);
        bool active = _bodyBias.Active || _bodyContact.Active || _bodyMotion.Active || _bodyFlow.Active || _bodyReveal.Active || _bodyOptics.Active;
        double x = _bodyMotion.X;
        var shell = Outline.Island(x,_bodyFlow.State,_bodyBias.X,_bodyContact,tune,
            NormalBarWidth,CollapsedHeight,NormalBarShape.Radius,ExpandedWidth,ExpandedHeight,ExpandedRadius);
        _morphing = active;
        if (!active) _cachedClipW = -1;
        SetIslandShape(active ? new IslandShape(shell.Right-shell.Left,shell.Bottom-shell.Top,
            Lerp(NormalBarShape.Radius,ExpandedRadius,x)) : _shapeTo);
        if (active)
        {
            _bodyClip.Write(shell);
            _bodyOffset.X = -shell.Left;
            _bodyOffset.Y = -shell.Top;
            _bodyClip.Transform = _bodyOffset;
            IslandBorder.Clip = _bodyClip;
        }
        ExpandedContent.Opacity = Tokens.Unit(_bodyReveal.X);
        HeaderContent.Opacity = 1 - ExpandedContent.Opacity;
        if(!active) UpdateInteractionPerformancePause();
        return active;
    }
}
