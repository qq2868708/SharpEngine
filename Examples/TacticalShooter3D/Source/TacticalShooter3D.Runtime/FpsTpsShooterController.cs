using System.Numerics;
using SharpEngine.Assets;
using SharpEngine.Audio;
using SharpEngine.Components;
using SharpEngine.Input;
using SharpEngine.Mathematics;

namespace TacticalShooter3D.Runtime;

[ComponentTypeId("c710f5a1-3b2c-4e8a-9d11-7e5a0c4b1101")]
[ComponentSchemaVersion(1)]
[AddComponentMenu("Shooter/FPS TPS Shooter Controller")]
public sealed partial class FpsTpsShooterController : SharpComponent
{
    private const string ShooterContextId = "project://input/contexts/shooter";
    private const string MoveActionId = "project://input/actions/shooter.move";
    private const string LookActionId = "project://input/actions/shooter.look";
    private const string FireActionId = "project://input/actions/shooter.fire";
    private const string AimActionId = "project://input/actions/shooter.aim";
    private const string ToggleViewActionId = "project://input/actions/shooter.toggle-view";
    private const string ReloadActionId = "project://input/actions/shooter.reload";
    private const string JumpActionId = "project://input/actions/shooter.jump";
    private const string SprintActionId = "project://input/actions/shooter.sprint";

    public string CameraEntityId = "main-camera";
    public string BodyEntityId = "operator-body";
    public string WeaponPivotEntityId = "weapon-pivot";
    public string MuzzleFlashEntityId = "muzzle-flash";
    public string MuzzleLightEntityId = "muzzle-light";
    public string TracerBeamEntityId = "tracer-beam";
    public AssetRef<AudioClipAsset> ShotClip = new("project://audio/rifle-shot");
    public AssetRef<AudioClipAsset> HitClip = new("project://audio/target-hit");
    public AssetRef<AudioClipAsset> DestroyedClip = new("project://audio/target-destroyed");
    public AssetRef<AudioClipAsset> ReloadClip = new("project://audio/reload-click");
    public bool StartInThirdPerson = true;
    [Range(1.0, 20.0)]
    public float MoveSpeed = 6.4f;
    [Range(1.0, 3.0)]
    public float SprintMultiplier = 1.48f;
    [Range(5, 120)]
    public int MagazineSize = 30;

    private readonly List<IDisposable> InputRegistrations = new();
    private bool InputBound;

    private Vector2 MoveInput;
    private Vector2 PendingLookDelta;
    private bool FireHeld;
    private bool AimHeld;
    private bool SprintHeld;
    private bool JumpQueued;

    private float YawDegrees;
    private float PitchDegrees = -4.0f;
    private float VerticalVelocity;
    private bool IsGrounded = true;

    private bool ThirdPersonActive = true;
    private float CameraBlend = 1.0f;
    private float AimBlend;
    private float WalkCycle;

    private int CurrentAmmoValue = 30;
    private bool ReloadingValue;
    private float ReloadTimer;
    private float FireCooldown;
    private float RecoilKick;
    private float MuzzleFlashTimer;
    private float TracerTimer;
    private float HitMarkerTimer;
    private bool LastHitWasCrit;

    private int ScoreValue;
    private int ShotsFiredValue;
    private int ShotsHitValue;
    private int ComboStreakValue;
    private int DestroyedCountValue;
    private string LastEventFeed = "按 V 键在 FPS / TPS 间无缝切换，左键射击巡逻靶机";

    public bool IsFirstPerson
    {
        get
        {
            return !ThirdPersonActive;
        }
    }

    public int Score
    {
        get
        {
            return ScoreValue;
        }
    }

    public int CurrentAmmo
    {
        get
        {
            return CurrentAmmoValue;
        }
    }

    public int DestroyedCount
    {
        get
        {
            return DestroyedCountValue;
        }
    }

    public static void Validate(in GeneratedState State, ComponentDiagnosticSink Diagnostics)
    {
        if (State.MagazineSize < 5)
        {
            Diagnostics.Error("SHOOTER_MAG_INVALID", nameof(MagazineSize), "MagazineSize must be at least 5");
        }
        if (State.MoveSpeed <= 0.5f)
        {
            Diagnostics.Error("SHOOTER_SPEED_INVALID", nameof(MoveSpeed), "MoveSpeed must be greater than 0.5");
        }
    }

    protected override void OnStart()
    {
        TacticalShooterRuntimeModule.ActiveController = this;
        ThirdPersonActive = StartInThirdPerson;
        CameraBlend = ThirdPersonActive ? 1.0f : 0.0f;
        CurrentAmmoValue = Math.Max(5, MagazineSize);
        BindInput();
        UpdateCameraAndWeapon(0.0f);
        SyncHud();
    }

    protected override void OnDisable()
    {
        UnbindInput();
        if (ReferenceEquals(TacticalShooterRuntimeModule.ActiveController, this))
        {
            TacticalShooterRuntimeModule.ActiveController = null;
        }
    }

    protected override void OnUpdate(float DeltaSeconds)
    {
        var ClampedDt = Math.Clamp(DeltaSeconds, 0.0f, 0.05f);
        if (!InputBound)
        {
            BindInput();
        }

        UpdateLookAndMovement(ClampedDt);
        UpdateCombatTimers(ClampedDt);
        if (FireHeld && FireCooldown <= 0.0f && !ReloadingValue)
        {
            FireShot();
        }
        UpdateCameraAndWeapon(ClampedDt);
        SyncHud();
    }

    public void ToggleCameraMode()
    {
        ThirdPersonActive = !ThirdPersonActive;
        LastEventFeed = ThirdPersonActive
            ? "已切换至 TPS 越肩视角（展示角色模型与持枪姿态）"
            : "已切换至 FPS 第一人称视角（精准步枪视图）";
        SyncHud();
    }

    public void StartReload()
    {
        var MaxMag = Math.Max(5, MagazineSize);
        if (ReloadingValue || CurrentAmmoValue >= MaxMag)
        {
            return;
        }
        ReloadingValue = true;
        ReloadTimer = 1.15f;
        LastEventFeed = "更换脉冲弹匣中…";
        PlaySound(ReloadClip, 0.85f);
        SyncHud();
    }

    public bool FireShot()
    {
        if (!IsAlive || ReloadingValue)
        {
            return false;
        }
        if (CurrentAmmoValue <= 0)
        {
            StartReload();
            return false;
        }

        CurrentAmmoValue--;
        ShotsFiredValue++;
        FireCooldown = 0.135f;
        RecoilKick = MathF.Min(1.0f, RecoilKick + (AimHeld ? 0.28f : 0.48f));
        PitchDegrees = Math.Clamp(PitchDegrees + (AimHeld ? 0.55f : 0.95f), -72.0f, 72.0f);
        MuzzleFlashTimer = 0.055f;
        TracerTimer = 0.075f;
        PlaySound(ShotClip, 0.85f);

        ComputeCameraPose(out var CamPos, out var CamRot);
        var RayForward = Vector3.Normalize(Vector3.Transform(-Vector3.UnitZ, CamRot));
        var SpreadRadians = (AimHeld ? 0.002f : 0.009f) * (1.0f + RecoilKick * 0.5f);
        var RayDir = ApplyDeterministicSpread(RayForward, CamRot, SpreadRadians, ShotsFiredValue);

        ShooterTargetComponent? BestTarget = null;
        var BestDistance = 75.0f;
        var BestCrit = false;

        var Entities = World.Entities;
        for (var Index = 0; Index < Entities.Count; Index++)
        {
            var Target = Entities[Index].GetComponent<ShooterTargetComponent>();
            if (Target is null || Target.IsDestroyed)
            {
                continue;
            }
            if (Target.TryRaycast(CamPos, RayDir, out var HitDist, out var IsCrit) && HitDist < BestDistance)
            {
                BestDistance = HitDist;
                BestTarget = Target;
                BestCrit = IsCrit;
            }
        }

        var HitPoint = CamPos + (RayDir * BestDistance);
        UpdateTracerVisual(HitPoint);

        if (BestTarget is not null)
        {
            ShotsHitValue++;
            ComboStreakValue++;
            HitMarkerTimer = 0.24f;
            LastHitWasCrit = BestCrit;
            var Damage = BestCrit ? 50 : 25;
            var Destroyed = BestTarget.ApplyDamage(Damage, out var AwardedScore);
            if (Destroyed)
            {
                DestroyedCountValue++;
                var Multiplier = 1 + Math.Min(4, ComboStreakValue / 4);
                var TotalAward = AwardedScore * Multiplier;
                ScoreValue += TotalAward;
                LastEventFeed = BestCrit
                    ? $"核心击毁 {BestTarget.Entity.Name}！+{TotalAward} 分 (连击 x{ComboStreakValue})"
                    : $"击毁 {BestTarget.Entity.Name}！+{TotalAward} 分";
                PlaySound(DestroyedClip, 0.92f);
            }
            else
            {
                ScoreValue += BestCrit ? 25 : 10;
                LastEventFeed = BestCrit
                    ? $"核心暴击 {BestTarget.Entity.Name} (-{Damage} HP)"
                    : $"命中 {BestTarget.Entity.Name} (-{Damage} HP)";
                PlaySound(HitClip, 0.80f);
            }
        }
        else
        {
            ComboStreakValue = 0;
        }

        if (CurrentAmmoValue == 0)
        {
            StartReload();
        }
        else
        {
            SyncHud();
        }
        return BestTarget is not null;
    }

    private void UpdateLookAndMovement(float DeltaSeconds)
    {
        if (PendingLookDelta.LengthSquared() > 0.0f)
        {
            var Sensitivity = AimHeld ? 0.09f : 0.16f;
            YawDegrees = Mathf.Repeat(YawDegrees - (PendingLookDelta.X * Sensitivity) + 180.0f, 360.0f) - 180.0f;
            PitchDegrees = Math.Clamp(PitchDegrees - (PendingLookDelta.Y * Sensitivity), -72.0f, 72.0f);
            PendingLookDelta = Vector2.Zero;
        }

        var Transform = Entity.GetComponent<TransformComponent>();
        if (Transform is null)
        {
            return;
        }

        var YawQuat = QuaternionMath.Euler(new Vector3(0.0f, YawDegrees, 0.0f));
        var LocalMove = new Vector3(MoveInput.X, 0.0f, -MoveInput.Y);
        var Horizontal = Vector3.Zero;
        if (LocalMove.LengthSquared() > 1e-4f)
        {
            var Dir = Vector3.Normalize(Vector3.Transform(LocalMove, YawQuat));
            var Speed = MoveSpeed * (SprintHeld && !AimHeld ? SprintMultiplier : 1.0f) * (AimHeld ? 0.65f : 1.0f);
            Horizontal = Dir * Speed * DeltaSeconds;
            WalkCycle += DeltaSeconds * (SprintHeld ? 11.5f : 8.0f);
        }

        if (JumpQueued && IsGrounded)
        {
            VerticalVelocity = 6.2f;
            IsGrounded = false;
        }
        JumpQueued = false;

        VerticalVelocity -= 17.5f * DeltaSeconds;
        var NextPos = Transform.Position + Horizontal + new Vector3(0.0f, VerticalVelocity * DeltaSeconds, 0.0f);
        if (NextPos.Y <= 0.0f)
        {
            NextPos.Y = 0.0f;
            VerticalVelocity = 0.0f;
            IsGrounded = true;
        }

        // Keep operator cleanly inside the tactical range perimeter
        NextPos.X = Math.Clamp(NextPos.X, -13.2f, 13.2f);
        NextPos.Z = Math.Clamp(NextPos.Z, -13.0f, 13.6f);
        Transform.Position = NextPos;
        Transform.Rotation = new Vector3(0.0f, YawDegrees, 0.0f);
    }

    private void UpdateCombatTimers(float DeltaSeconds)
    {
        if (FireCooldown > 0.0f)
        {
            FireCooldown = MathF.Max(0.0f, FireCooldown - DeltaSeconds);
        }
        if (RecoilKick > 0.0f)
        {
            RecoilKick = MathF.Max(0.0f, RecoilKick - (DeltaSeconds * 4.5f));
        }
        if (HitMarkerTimer > 0.0f)
        {
            HitMarkerTimer = MathF.Max(0.0f, HitMarkerTimer - DeltaSeconds);
        }
        if (MuzzleFlashTimer > 0.0f)
        {
            MuzzleFlashTimer = MathF.Max(0.0f, MuzzleFlashTimer - DeltaSeconds);
        }
        if (TracerTimer > 0.0f)
        {
            TracerTimer = MathF.Max(0.0f, TracerTimer - DeltaSeconds);
        }

        if (ReloadingValue)
        {
            ReloadTimer -= DeltaSeconds;
            if (ReloadTimer <= 0.0f)
            {
                ReloadingValue = false;
                CurrentAmmoValue = Math.Max(5, MagazineSize);
                LastEventFeed = "换弹完成，弹匣已满";
                PlaySound(ReloadClip, 0.75f);
            }
        }

        var TargetBlend = ThirdPersonActive ? 1.0f : 0.0f;
        var LerpStep = MathF.Min(1.0f, DeltaSeconds * 9.5f);
        CameraBlend += (TargetBlend - CameraBlend) * LerpStep;

        var TargetAim = AimHeld && !ReloadingValue ? 1.0f : 0.0f;
        AimBlend += (TargetAim - AimBlend) * MathF.Min(1.0f, DeltaSeconds * 12.0f);
    }

    private void UpdateCameraAndWeapon(float DeltaSeconds)
    {
        ComputeCameraPose(out var CamPos, out var CamRot);

        var CameraEntity = World.FindEntity(CameraEntityId);
        if (CameraEntity is not null)
        {
            var CameraTr = CameraEntity.GetComponent<TransformComponent>();
            if (CameraTr is not null)
            {
                CameraTr.Position = CamPos;
                CameraTr.Rotation = new Vector3(PitchDegrees, YawDegrees, 0.0f);
            }
            var CameraComp = CameraEntity.GetComponent<CameraComponent>();
            if (CameraComp is not null)
            {
                var BaseFov = Lerp(68.0f, 58.0f, CameraBlend);
                var AdsFov = Lerp(46.0f, 44.0f, CameraBlend);
                CameraComp.FieldOfView = Lerp(BaseFov, AdsFov, AimBlend);
            }
        }

        // Toggle Operator body mesh smoothly so FPS mode never clips inside helmet
        var BodyEntity = World.FindEntity(BodyEntityId);
        if (BodyEntity is not null)
        {
            var BodyTransform = BodyEntity.GetComponent<TransformComponent>();
            if (BodyTransform is not null)
            {
                BodyTransform.Scale = CameraBlend >= 0.28f
                    ? Vector3.One
                    : new Vector3(0.001f, 0.001f, 0.001f);
            }
        }

        // Position Pulse Rifle cleanly for both FPS viewmodel and TPS held stance
        var WeaponEntity = World.FindEntity(WeaponPivotEntityId);
        if (WeaponEntity is not null)
        {
            var PlayerTransform = Entity.GetComponent<TransformComponent>();
            var PlayerPos = PlayerTransform?.Position ?? Vector3.Zero;
            var PlayerYawRot = QuaternionMath.Euler(new Vector3(0.0f, YawDegrees, 0.0f));

            var BobX = MathF.Sin(WalkCycle) * (AimHeld ? 0.004f : 0.012f);
            var BobY = MathF.Abs(MathF.Cos(WalkCycle)) * (AimHeld ? 0.004f : 0.012f);
            var ReloadDip = ReloadingValue ? MathF.Sin(Math.Clamp(1.0f - (ReloadTimer / 1.15f), 0.0f, 1.0f) * MathF.PI) : 0.0f;

            var FpsLocal = new Vector3(
                Lerp(0.24f, 0.015f, AimBlend) + BobX,
                Lerp(-0.20f, -0.145f, AimBlend) - BobY - (ReloadDip * 0.16f),
                Lerp(-0.46f, -0.40f, AimBlend) + (RecoilKick * 0.065f));
            var FpsPos = CamPos + Vector3.Transform(FpsLocal, CamRot);
            var FpsEuler = new Vector3(
                PitchDegrees + (RecoilKick * 5.0f) - (ReloadDip * 28.0f),
                YawDegrees,
                ReloadDip * 14.0f);

            var TpsPos = PlayerPos + Vector3.Transform(new Vector3(0.35f, 1.16f - (ReloadDip * 0.12f), -0.22f + (RecoilKick * 0.05f)), PlayerYawRot);
            var TpsEuler = new Vector3(PitchDegrees * 0.7f + (RecoilKick * 4.0f), YawDegrees, 0.0f);

            var FinalWeaponPos = Vector3.Lerp(FpsPos, TpsPos, CameraBlend);
            var FinalWeaponEuler = Vector3.Lerp(FpsEuler, TpsEuler, CameraBlend);
            var WeaponTr = WeaponEntity.GetComponent<TransformComponent>();
            if (WeaponTr is not null)
            {
                WeaponTr.Position = FinalWeaponPos;
                WeaponTr.Rotation = FinalWeaponEuler;
            }
        }

        // Update muzzle flash & muzzle dynamic light
        var FlashEntity = World.FindEntity(MuzzleFlashEntityId);
        if (FlashEntity is not null)
        {
            var FlashTransform = FlashEntity.GetComponent<TransformComponent>();
            if (FlashTransform is not null)
            {
                if (MuzzleFlashTimer > 0.0f)
                {
                    var Scale = 0.65f + (MuzzleFlashTimer * 10.0f);
                    FlashTransform.Scale = new Vector3(Scale, Scale, Scale);
                    FlashTransform.Rotation = new Vector3(0.0f, 0.0f, (ShotsFiredValue * 47.0f) % 360.0f);
                }
                else
                {
                    FlashTransform.Scale = new Vector3(0.001f, 0.001f, 0.001f);
                }
            }
        }

        var LightEntity = World.FindEntity(MuzzleLightEntityId);
        if (LightEntity is not null)
        {
            var LightComp = LightEntity.GetComponent<PointLightComponent>();
            if (LightComp is not null)
            {
                LightComp.Intensity = MuzzleFlashTimer > 0.0f ? 8.5f : 0.0f;
            }
        }

        if (TracerTimer <= 0.0f)
        {
            var TracerEntity = World.FindEntity(TracerBeamEntityId);
            if (TracerEntity is not null)
            {
                var TracerTr = TracerEntity.GetComponent<TransformComponent>();
                if (TracerTr is not null)
                {
                    TracerTr.Scale = new Vector3(0.001f, 0.001f, 0.001f);
                }
            }
        }
    }

    private void UpdateTracerVisual(Vector3 HitPoint)
    {
        var TracerEntity = World.FindEntity(TracerBeamEntityId);
        var WeaponEntity = World.FindEntity(WeaponPivotEntityId);
        if (TracerEntity is null || WeaponEntity is null)
        {
            return;
        }

        var WeaponTr = WeaponEntity.GetComponent<TransformComponent>();
        var TracerTr = TracerEntity.GetComponent<TransformComponent>();
        if (WeaponTr is null || TracerTr is null)
        {
            return;
        }

        var WeaponRot = QuaternionMath.Euler(WeaponTr.Rotation);
        var MuzzlePos = WeaponTr.Position + Vector3.Transform(new Vector3(0.0f, 0.022f, -0.82f), WeaponRot);
        var Delta = HitPoint - MuzzlePos;
        var Length = Delta.Length();
        if (Length < 0.05f)
        {
            return;
        }

        var Dir = Delta / Length;
        var BeamYaw = MathF.Atan2(-Dir.X, -Dir.Z) * Mathf.Rad2Deg;
        var BeamPitch = MathF.Asin(Math.Clamp(Dir.Y, -1.0f, 1.0f)) * Mathf.Rad2Deg;
        TracerTr.Position = MuzzlePos;
        TracerTr.Rotation = new Vector3(BeamPitch, BeamYaw, 0.0f);
        TracerTr.Scale = new Vector3(1.0f, 1.0f, Length);
    }

    private void ComputeCameraPose(out Vector3 Position, out Quaternion Rotation)
    {
        var Transform = Entity.GetComponent<TransformComponent>();
        var PlayerPos = Transform?.Position ?? Vector3.Zero;
        Rotation = QuaternionMath.Euler(new Vector3(PitchDegrees, YawDegrees, 0.0f));

        var FpsEyePos = PlayerPos + new Vector3(0.0f, 1.62f, 0.0f);
        var ShoulderX = Lerp(0.68f, 0.54f, AimBlend);
        var ShoulderDist = Lerp(3.35f, 2.05f, AimBlend);
        var Pivot = PlayerPos + new Vector3(0.0f, 1.66f, 0.0f);
        var TpsPos = Pivot + Vector3.Transform(new Vector3(ShoulderX, 0.08f, ShoulderDist), Rotation);
        TpsPos.Y = MathF.Max(0.45f, TpsPos.Y);

        Position = Vector3.Lerp(FpsEyePos, TpsPos, CameraBlend);
    }

    private void SyncHud()
    {
        var Hud = TacticalShooterRuntimeModule.ActiveHudViewModel;
        if (Hud is null)
        {
            return;
        }

        var MaxMag = Math.Max(5, MagazineSize);
        var Wave = 1 + (DestroyedCountValue / 6);
        var ReloadPct = ReloadingValue
            ? Math.Clamp((1.0f - (ReloadTimer / 1.15f)) * 100.0f, 0.0f, 100.0f)
            : ((double)CurrentAmmoValue / MaxMag * 100.0);
        var BaseSpread = AimHeld ? 4.5 : (ThirdPersonActive ? 11.0 : 9.0);
        var Spread = BaseSpread + (RecoilKick * 16.0);
        var HitAlpha = Math.Clamp(HitMarkerTimer / 0.24f, 0.0f, 1.0f);

        Hud.UpdateHud(
            IsFirstPerson: !ThirdPersonActive,
            IsAiming: AimHeld,
            IsReloading: ReloadingValue,
            Score: ScoreValue,
            Wave: Wave,
            ShotsFired: ShotsFiredValue,
            ShotsHit: ShotsHitValue,
            Streak: ComboStreakValue,
            DestroyedCount: DestroyedCountValue,
            Ammo: CurrentAmmoValue,
            MagazineSize: MaxMag,
            ReloadPercent: ReloadPct,
            Spread: Spread,
            HitAlpha: HitAlpha,
            IsCrit: LastHitWasCrit,
            FeedMessage: LastEventFeed);
    }

    private void BindInput()
    {
        var Input = World.Instance.Input;
        if (Input is null || InputBound)
        {
            return;
        }

        var HasContext = Input.MappingContexts.Any(Context =>
            string.Equals(Context.Id, ShooterContextId, StringComparison.OrdinalIgnoreCase));
        if (!HasContext)
        {
            return;
        }

        InputRegistrations.Add(Input.ActivateContext(ShooterContextId));
        InputRegistrations.Add(Input.BindAction(InputRoute.Gameplay, MoveActionId, 10, Event =>
        {
            MoveInput = Event.Phase == InputActionPhase.Canceled
                ? Vector2.Zero
                : new Vector2(Event.Value.X, Event.Value.Y);
            return true;
        }));
        InputRegistrations.Add(Input.BindAction(InputRoute.Gameplay, LookActionId, 10, Event =>
        {
            if (Event.Phase != InputActionPhase.Canceled)
            {
                PendingLookDelta += new Vector2(Event.Value.X, Event.Value.Y);
            }
            return true;
        }));
        InputRegistrations.Add(Input.BindAction(InputRoute.Gameplay, FireActionId, 10, Event =>
        {
            FireHeld = Event.Phase != InputActionPhase.Canceled && !Event.Value.IsZero;
            return true;
        }));
        InputRegistrations.Add(Input.BindAction(InputRoute.Gameplay, AimActionId, 10, Event =>
        {
            AimHeld = Event.Phase != InputActionPhase.Canceled && !Event.Value.IsZero;
            return true;
        }));
        InputRegistrations.Add(Input.BindAction(InputRoute.Gameplay, ToggleViewActionId, 10, Event =>
        {
            if (Event.Phase == InputActionPhase.Performed)
            {
                ToggleCameraMode();
            }
            return true;
        }));
        InputRegistrations.Add(Input.BindAction(InputRoute.Gameplay, ReloadActionId, 10, Event =>
        {
            if (Event.Phase == InputActionPhase.Performed)
            {
                StartReload();
            }
            return true;
        }));
        InputRegistrations.Add(Input.BindAction(InputRoute.Gameplay, JumpActionId, 10, Event =>
        {
            if (Event.Phase == InputActionPhase.Performed)
            {
                JumpQueued = true;
            }
            return true;
        }));
        InputRegistrations.Add(Input.BindAction(InputRoute.Gameplay, SprintActionId, 10, Event =>
        {
            SprintHeld = Event.Phase != InputActionPhase.Canceled && !Event.Value.IsZero;
            return true;
        }));
        InputBound = true;
    }

    private void UnbindInput()
    {
        for (var Index = InputRegistrations.Count - 1; Index >= 0; Index--)
        {
            InputRegistrations[Index].Dispose();
        }
        InputRegistrations.Clear();
        InputBound = false;
        MoveInput = Vector2.Zero;
        PendingLookDelta = Vector2.Zero;
        FireHeld = false;
        AimHeld = false;
        SprintHeld = false;
    }

    private void PlaySound(AssetRef<AudioClipAsset> Clip, float Volume)
    {
        if (string.IsNullOrWhiteSpace(Clip.Id))
        {
            return;
        }
        _ = World.Audio.PlayOneShot(Clip.Id, Volume: Volume, Bus: AudioBus.Sfx);
    }

    private static Vector3 ApplyDeterministicSpread(
        Vector3 Forward,
        Quaternion CamRot,
        float SpreadRadians,
        int ShotIndex)
    {
        if (SpreadRadians <= 1e-5f)
        {
            return Forward;
        }
        var Angle = (ShotIndex * 2.39996f) % (MathF.PI * 2.0f);
        var Right = Vector3.Transform(Vector3.UnitX, CamRot);
        var Up = Vector3.Transform(Vector3.UnitY, CamRot);
        var Offset = (Right * MathF.Cos(Angle) + Up * MathF.Sin(Angle)) * SpreadRadians;
        return Vector3.Normalize(Forward + Offset);
    }

    private static float Lerp(float A, float B, float T)
    {
        return A + ((B - A) * Math.Clamp(T, 0.0f, 1.0f));
    }
}
