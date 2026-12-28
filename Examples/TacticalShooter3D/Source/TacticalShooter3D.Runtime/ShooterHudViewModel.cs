using SharpEngine.UI;

namespace TacticalShooter3D.Runtime;

[UiViewModel("shooter.hud", 1)]
public sealed partial class ShooterHudViewModel : UiViewModelBase
{
    private string CameraModeTextValue = "TPS 越肩视角  [V] 切换";
    private string ScoreTextValue = "得分 0  ·  第 1 波";
    private string StatsTextValue = "命中率 0%  ·  连击 x0  ·  击毁 0";
    private string EventFeedValue = "按 V 键在 FPS / TPS 间无缝切换，左键射击巡逻靶机";
    private string AmmoTextValue = "30 / 30";
    private string WeaponStateTextValue = "PULSE RIFLE MK-IV · 战备就绪";
    private double ReloadProgressValue = 100.0;
    private double CrosshairSpreadValue = 10.0;
    private double HitMarkerAlphaValue = 0.0;
    private bool HitMarkerCritValue;

    public string CameraModeText
    {
        get
        {
            return CameraModeTextValue;
        }
        set
        {
            SetField(ref CameraModeTextValue, value);
        }
    }

    public string ScoreText
    {
        get
        {
            return ScoreTextValue;
        }
        set
        {
            SetField(ref ScoreTextValue, value);
        }
    }

    public string StatsText
    {
        get
        {
            return StatsTextValue;
        }
        set
        {
            SetField(ref StatsTextValue, value);
        }
    }

    public string EventFeed
    {
        get
        {
            return EventFeedValue;
        }
        set
        {
            SetField(ref EventFeedValue, value);
        }
    }

    public string AmmoText
    {
        get
        {
            return AmmoTextValue;
        }
        set
        {
            SetField(ref AmmoTextValue, value);
        }
    }

    public string WeaponStateText
    {
        get
        {
            return WeaponStateTextValue;
        }
        set
        {
            SetField(ref WeaponStateTextValue, value);
        }
    }

    public double ReloadProgress
    {
        get
        {
            return ReloadProgressValue;
        }
        set
        {
            SetField(ref ReloadProgressValue, Math.Clamp(value, 0.0, 100.0));
        }
    }

    public double CrosshairSpread
    {
        get
        {
            return CrosshairSpreadValue;
        }
        set
        {
            SetField(ref CrosshairSpreadValue, Math.Clamp(value, 2.0, 42.0));
        }
    }

    public double HitMarkerAlpha
    {
        get
        {
            return HitMarkerAlphaValue;
        }
        set
        {
            SetField(ref HitMarkerAlphaValue, Math.Clamp(value, 0.0, 1.0));
        }
    }

    public bool HitMarkerCrit
    {
        get
        {
            return HitMarkerCritValue;
        }
        set
        {
            SetField(ref HitMarkerCritValue, value);
        }
    }

    public void UpdateHud(
        bool IsFirstPerson,
        bool IsAiming,
        bool IsReloading,
        int Score,
        int Wave,
        int ShotsFired,
        int ShotsHit,
        int Streak,
        int DestroyedCount,
        int Ammo,
        int MagazineSize,
        double ReloadPercent,
        double Spread,
        double HitAlpha,
        bool IsCrit,
        string FeedMessage)
    {
        CameraModeText = IsFirstPerson
            ? "FPS 第一人称  [V] 切换"
            : "TPS 越肩视角  [V] 切换";
        ScoreText = $"得分 {Score}  ·  第 {Wave} 波";
        var Accuracy = ShotsFired > 0
            ? (int)MathF.Round((float)ShotsHit * 100.0f / ShotsFired)
            : 0;
        StatsText = $"命中率 {Accuracy}%  ·  连击 x{Streak}  ·  击毁 {DestroyedCount}";
        AmmoText = $"{Ammo} / {MagazineSize}";
        if (IsReloading)
        {
            WeaponStateText = "PULSE RIFLE MK-IV · 正在换弹…";
        }
        else if (IsAiming)
        {
            WeaponStateText = "PULSE RIFLE MK-IV · 精准瞄准 (ADS)";
        }
        else if (Ammo <= 5)
        {
            WeaponStateText = "PULSE RIFLE MK-IV · 弹药偏低 [R]";
        }
        else
        {
            WeaponStateText = "PULSE RIFLE MK-IV · 战备就绪";
        }
        ReloadProgress = ReloadPercent;
        CrosshairSpread = Spread;
        HitMarkerAlpha = HitAlpha;
        HitMarkerCrit = IsCrit;
        if (!string.IsNullOrWhiteSpace(FeedMessage))
        {
            EventFeed = FeedMessage;
        }
    }

    [UiCommand("toggleView")]
    public void ToggleViewCommand()
    {
        TacticalShooterRuntimeModule.ActiveController?.ToggleCameraMode();
    }

    [UiCommand("reload")]
    public void ReloadCommand()
    {
        TacticalShooterRuntimeModule.ActiveController?.StartReload();
    }
}
