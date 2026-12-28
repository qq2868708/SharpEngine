using System.Numerics;
using SharpEngine.UI;

namespace TacticalShooter3D.Runtime;

[UiWidget("shooter.crosshair", "Tactical Crosshair", "Shooter")]
public sealed class CrosshairWidget : UiWidget
{
    private double SpreadValue = 10.0;
    private double HitAlphaValue = 0.0;
    private bool IsCritValue;

    public CrosshairWidget() : base("CustomWidget", "presentation")
    {
        HitTestVisible = false;
        Interactive = false;
    }

    [UiProperty(Name = "spread")]
    public double Spread
    {
        get
        {
            return SpreadValue;
        }
        set
        {
            var Clamped = double.IsFinite(value) ? Math.Clamp(value, 2.0, 42.0) : 10.0;
            if (Math.Abs(SpreadValue - Clamped) > 0.01)
            {
                SpreadValue = Clamped;
                InvalidatePaint();
            }
        }
    }

    [UiProperty(Name = "hitAlpha")]
    public double HitAlpha
    {
        get
        {
            return HitAlphaValue;
        }
        set
        {
            var Clamped = double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 0.0;
            if (Math.Abs(HitAlphaValue - Clamped) > 0.01)
            {
                HitAlphaValue = Clamped;
                InvalidatePaint();
            }
        }
    }

    [UiProperty(Name = "isCrit")]
    public bool IsCrit
    {
        get
        {
            return IsCritValue;
        }
        set
        {
            if (IsCritValue != value)
            {
                IsCritValue = value;
                InvalidatePaint();
            }
        }
    }

    protected override UiSize MeasureCore(UiSize AvailableSize)
    {
        return new UiSize(120.0f, 120.0f);
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Cx = ArrangedBounds.X + (ArrangedBounds.Width * 0.5f);
        var Cy = ArrangedBounds.Y + (ArrangedBounds.Height * 0.5f);
        var Gap = (float)SpreadValue;
        const float ArmLength = 10.0f;
        const float Thickness = 2.0f;

        var OutlineColor = new UiColor(10, 16, 26, 185);
        var MainColor = new UiColor(96, 232, 255, 240);

        // Shadow outline bars
        DrawList.AddRectFilled(new UiRect(Cx - Gap - ArmLength - 1.0f, Cy - 2.0f, ArmLength + 2.0f, 4.0f), OutlineColor);
        DrawList.AddRectFilled(new UiRect(Cx + Gap - 1.0f, Cy - 2.0f, ArmLength + 2.0f, 4.0f), OutlineColor);
        DrawList.AddRectFilled(new UiRect(Cx - 2.0f, Cy - Gap - ArmLength - 1.0f, 4.0f, ArmLength + 2.0f), OutlineColor);
        DrawList.AddRectFilled(new UiRect(Cx - 2.0f, Cy + Gap - 1.0f, 4.0f, ArmLength + 2.0f), OutlineColor);

        // Crisp 4-way crosshair arms
        DrawList.AddRectFilled(new UiRect(Cx - Gap - ArmLength, Cy - (Thickness * 0.5f), ArmLength, Thickness), MainColor);
        DrawList.AddRectFilled(new UiRect(Cx + Gap, Cy - (Thickness * 0.5f), ArmLength, Thickness), MainColor);
        DrawList.AddRectFilled(new UiRect(Cx - (Thickness * 0.5f), Cy - Gap - ArmLength, Thickness, ArmLength), MainColor);
        DrawList.AddRectFilled(new UiRect(Cx - (Thickness * 0.5f), Cy + Gap, Thickness, ArmLength), MainColor);

        // Center precision dot
        DrawList.AddCircleFilled(new Vector2(Cx, Cy), 2.0f, new UiColor(245, 252, 255, 255), 10);

        // Hitmarker X on impact
        if (HitAlphaValue > 0.02)
        {
            var Alpha = (byte)Math.Clamp((int)MathF.Round((float)HitAlphaValue * 255.0f), 0, 255);
            var MarkerColor = IsCritValue
                ? new UiColor(255, 198, 52, Alpha)
                : new UiColor(255, 86, 86, Alpha);
            const float Inner = 6.0f;
            const float Outer = 16.0f;
            DrawList.AddLine(new Vector2(Cx - Outer, Cy - Outer), new Vector2(Cx - Inner, Cy - Inner), MarkerColor, 2.4f);
            DrawList.AddLine(new Vector2(Cx + Inner, Cy - Inner), new Vector2(Cx + Outer, Cy - Outer), MarkerColor, 2.4f);
            DrawList.AddLine(new Vector2(Cx - Outer, Cy + Outer), new Vector2(Cx - Inner, Cy + Inner), MarkerColor, 2.4f);
            DrawList.AddLine(new Vector2(Cx + Inner, Cy + Inner), new Vector2(Cx + Outer, Cy + Outer), MarkerColor, 2.4f);
        }
    }
}
