using SharpEngine.UI;

namespace UiShowcase.Runtime;

[UiBehavior("showcase.interactive-accent", "Interactive Accent", "Interaction")]
public sealed partial class InteractiveAccentBehavior : UiBehaviorBase
{
    private bool IsHoverActiveValue;
    private bool IsPressActiveValue;
    private float CurrentScale = 1.0f;
    private float PulsePhase;

    [UiProperty(Name = "hoverScale")]
    public float HoverScale
    {
        get;
        set;
    } = 1.025f;

    [UiProperty(Name = "pressScale")]
    public float PressScale
    {
        get;
        set;
    } = 0.975f;

    [UiProperty(Name = "pulseSpeed")]
    public float PulseSpeed
    {
        get;
        set;
    } = 3.2f;

    [UiProperty(Name = "accentHex")]
    public string AccentHex
    {
        get;
        set;
    } = "#22D3EEFF";

    [UiProperty(Name = "enablePulse")]
    public bool EnablePulse
    {
        get;
        set;
    } = true;

    public bool IsHoverActive
    {
        get
        {
            return IsHoverActiveValue;
        }
    }

    public bool IsPressActive
    {
        get
        {
            return IsPressActiveValue;
        }
    }

    public int HoverCount
    {
        get;
        private set;
    }

    public int PressCount
    {
        get;
        private set;
    }

    public int TickCount
    {
        get;
        private set;
    }

    protected override void OnHoverChanged(bool IsHovered)
    {
        IsHoverActiveValue = IsHovered;
        if (IsHovered)
        {
            HoverCount++;
        }
        else if (Owner is not null)
        {
            Owner.AnimatedBorderColor = null;
        }
        Owner?.InvalidatePaint();
    }

    protected override void OnPointerDown(float X, float Y, uint Button)
    {
        if (Button == 1)
        {
            IsPressActiveValue = true;
            PressCount++;
            Owner?.InvalidatePaint();
        }
    }

    protected override void OnPointerUp(float X, float Y, uint Button)
    {
        if (Button == 1 && IsPressActiveValue)
        {
            IsPressActiveValue = false;
            Owner?.InvalidatePaint();
        }
    }

    protected override void OnDetach()
    {
        if (Owner is not null)
        {
            Owner.RenderScale = 1.0f;
            Owner.AnimatedBorderColor = null;
        }
    }

    protected override void OnTick(float DeltaSeconds, ref bool KeepAnimating)
    {
        TickCount++;
        var TargetOwner = Owner;
        if (TargetOwner is null)
        {
            return;
        }

        var TargetScale = IsPressActiveValue
            ? PressScale
            : IsHoverActiveValue
                ? HoverScale
                : 1.0f;

        var Blend = Math.Clamp(DeltaSeconds * 16.0f, 0.0f, 1.0f);
        if (MathF.Abs(CurrentScale - TargetScale) > 0.0005f)
        {
            CurrentScale += (TargetScale - CurrentScale) * Blend;
            TargetOwner.RenderScale = CurrentScale;
            TargetOwner.InvalidatePaint();
            KeepAnimating = true;
        }
        else if (MathF.Abs(TargetOwner.RenderScale - TargetScale) > 0.0005f)
        {
            CurrentScale = TargetScale;
            TargetOwner.RenderScale = TargetScale;
            TargetOwner.InvalidatePaint();
        }

        if (IsHoverActiveValue && EnablePulse)
        {
            PulsePhase += DeltaSeconds * MathF.Max(0.5f, PulseSpeed);
            var Pulse = 0.55f + 0.45f * MathF.Sin(PulsePhase);
            var BaseAccent = UiColor.Parse(AccentHex, new UiColor(34, 211, 238, 255));
            TargetOwner.AnimatedBorderColor = UiColorUtilities.Lerp(BaseAccent.MultiplyAlpha(0.55f), UiColor.White, Pulse * 0.35f);
            TargetOwner.InvalidatePaint();
            KeepAnimating = true;
        }
    }
}
