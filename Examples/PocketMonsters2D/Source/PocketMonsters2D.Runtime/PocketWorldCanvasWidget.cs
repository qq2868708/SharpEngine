using System.Numerics;
using SharpEngine.UI;

namespace PocketMonsters2D.Runtime;

[UiWidget("pocket.world-canvas", "Pocket 2D Canvas", "PocketRPG")]
public sealed class PocketWorldCanvasWidget : UiWidget
{
    private const string TilesetUri = "project://textures/overworld-tileset";
    private const string TrainerUri = "project://textures/trainer-sprites";
    private const string PocketBallUri = "project://textures/pocket-ball";

    private int StateRevisionValue;

    public PocketWorldCanvasWidget() : base("CustomWidget", "region")
    {
        Interactive = true;
        Focusable = true;
    }

    [UiProperty(Name = "stateRevision")]
    public int StateRevision
    {
        get
        {
            return StateRevisionValue;
        }
        set
        {
            if (StateRevisionValue != value)
            {
                StateRevisionValue = value;
                InvalidatePaint();
            }
        }
    }

    protected override UiSize MeasureCore(UiSize AvailableSize)
    {
        var Width = float.IsFinite(AvailableSize.Width) && AvailableSize.Width > 0.0f ? AvailableSize.Width : 960.0f;
        var Height = float.IsFinite(AvailableSize.Height) && AvailableSize.Height > 0.0f ? AvailableSize.Height : 540.0f;
        return new UiSize(Width, Height);
    }

    protected override bool OnPointerDown(float X, float Y, uint Button, uint Modifiers)
    {
        Host?.Focus(this);
        return true;
    }

    protected override bool OnKeyDown(uint KeyCode, uint Modifiers)
    {
        var State = PocketMonstersRuntimeModule.ActiveGameState;
        if (State is null)
        {
            return false;
        }

        // WASD / Arrow Keys
        if (KeyCode is 0x57 or 0x26)
        {
            State.TryStep(PocketDirection.Up);
            return true;
        }
        if (KeyCode is 0x53 or 0x28)
        {
            State.TryStep(PocketDirection.Down);
            return true;
        }
        if (KeyCode is 0x41 or 0x25)
        {
            State.TryStep(PocketDirection.Left);
            return true;
        }
        if (KeyCode is 0x44 or 0x27)
        {
            State.TryStep(PocketDirection.Right);
            return true;
        }
        // E / Enter / Space
        if (KeyCode is 0x45 or 0x0D or 0x20)
        {
            if (State.Mode == PocketMode.Overworld)
            {
                State.InteractInOverworld();
            }
            else
            {
                State.ExecuteBattleMove(UsePrimaryMove: true);
            }
            return true;
        }
        // 1-4 quick battle/overworld actions
        if (KeyCode == 0x31)
        {
            State.HandleActionSlot(1);
            return true;
        }
        if (KeyCode == 0x32)
        {
            State.HandleActionSlot(2);
            return true;
        }
        if (KeyCode == 0x33)
        {
            State.HandleActionSlot(3);
            return true;
        }
        if (KeyCode == 0x34)
        {
            State.HandleActionSlot(4);
            return true;
        }
        if (KeyCode == 0x1B && State.Mode == PocketMode.Battle)
        {
            State.RunFromBattle();
            return true;
        }
        return false;
    }

    protected override void Paint(UiCanvasDrawList DrawList)
    {
        var Bounds = ArrangedBounds;
        if (Bounds.Width <= 1.0f || Bounds.Height <= 1.0f)
        {
            return;
        }

        DrawList.PushClip(Bounds);
        DrawList.AddRectFilled(Bounds, new UiColor(22, 34, 46, 255));

        var State = PocketMonstersRuntimeModule.ActiveGameState;
        if (State is null)
        {
            DrawList.AddText(
                Bounds,
                "Pocket Monsters 2D Canvas (Preview)",
                UiFontRole.Bold,
                16.0f,
                new UiColor(235, 244, 255, 255),
                UiTextAlignment.Center,
                UiVerticalAlignment.Center);
            DrawList.PopClip();
            return;
        }

        if (State.Mode == PocketMode.Battle && State.WildMonster is not null)
        {
            PaintBattleStage(DrawList, Bounds, State);
        }
        else
        {
            PaintOverworld(DrawList, Bounds, State);
        }

        if (State.EncounterFlashAlpha > 0.01f)
        {
            var Alpha = (byte)Math.Clamp((int)MathF.Round(State.EncounterFlashAlpha * 230.0f), 0, 230);
            DrawList.AddRectFilled(Bounds, new UiColor(255, 255, 255, Alpha));
        }

        DrawList.PopClip();
    }

    private void PaintOverworld(UiCanvasDrawList DrawList, UiRect Bounds, PocketGameState State)
    {
        var TileSize = MathF.Floor(MathF.Min(
            Bounds.Width / PocketGameState.MapWidth,
            Bounds.Height / PocketGameState.MapHeight));
        TileSize = MathF.Max(16.0f, TileSize);

        var MapPixelW = TileSize * PocketGameState.MapWidth;
        var MapPixelH = TileSize * PocketGameState.MapHeight;
        var OriginX = MathF.Floor(Bounds.X + ((Bounds.Width - MapPixelW) * 0.5f));
        var OriginY = MathF.Floor(Bounds.Y + ((Bounds.Height - MapPixelH) * 0.5f));

        var TilesetTex = Host?.ResolveTexture(TilesetUri) ?? default;
        var TrainerTex = Host?.ResolveTexture(TrainerUri) ?? default;

        // Draw 20x14 tilemap
        for (var Y = 0; Y < PocketGameState.MapHeight; Y++)
        {
            for (var X = 0; X < PocketGameState.MapWidth; X++)
            {
                var Tile = PocketGameState.GetTile(X, Y);
                var TileRect = new UiRect(OriginX + (X * TileSize), OriginY + (Y * TileSize), TileSize, TileSize);
                if (TilesetTex.TextureId > 0)
                {
                    var AtlasCol = Tile % 8;
                    var AtlasRow = Tile / 8;
                    var Uv = new UiRect(AtlasCol / 8.0f, AtlasRow / 4.0f, 1.0f / 8.0f, 1.0f / 4.0f);
                    DrawList.AddImage(TileRect, TilesetTex.TextureId, UiColor.White, Uv);
                }
                else
                {
                    DrawList.AddRectFilled(TileRect, FallbackTileColor(Tile));
                }
            }
        }

        // Building sign badges
        DrawWorldTag(DrawList, OriginX + (6.2f * TileSize), OriginY + (1.6f * TileSize), TileSize * 2.6f, "精灵中心", new UiColor(214, 58, 66, 235));
        DrawWorldTag(DrawList, OriginX + (11.2f * TileSize), OriginY + (1.6f * TileSize), TileSize * 2.6f, "青木研究所", new UiColor(46, 108, 194, 235));

        // Draw NPCs
        var Npcs = State.Npcs;
        for (var Index = 0; Index < Npcs.Count; Index++)
        {
            var Npc = Npcs[Index];
            var NpcRect = new UiRect(OriginX + (Npc.TileX * TileSize), OriginY + (Npc.TileY * TileSize), TileSize, TileSize);
            if (TrainerTex.TextureId > 0)
            {
                var Uv = new UiRect(Npc.SpriteCol / 4.0f, 3.0f / 4.0f, 0.25f, 0.25f);
                DrawList.AddImage(NpcRect, TrainerTex.TextureId, UiColor.White, Uv);
            }
            var BadgeColor = Npc.HealsParty ? new UiColor(238, 86, 126, 240) : new UiColor(52, 132, 224, 240);
            var BadgeText = Npc.HealsParty ? "+" : "!";
            var Bob = MathF.Sin((State.ElapsedSeconds * 4.0f) + Index) * 2.5f;
            var Marker = new UiRect(NpcRect.X + (TileSize * 0.28f), NpcRect.Y - (TileSize * 0.44f) + Bob, TileSize * 0.44f, TileSize * 0.42f);
            DrawList.AddRoundedRectFilled(Marker, BadgeColor, UiCornerRadius.All(4.0f));
            DrawList.AddText(Marker, BadgeText, UiFontRole.Bold, 11.0f, UiColor.White, UiTextAlignment.Center, UiVerticalAlignment.Center);
        }

        // Draw Player Trainer with soft shadow + 4-direction animated sprite
        var PlayerX = OriginX + (State.PlayerRenderX * TileSize);
        var PlayerY = OriginY + (State.PlayerRenderY * TileSize);
        DrawList.AddCircleFilled(
            new Vector2(PlayerX + (TileSize * 0.5f), PlayerY + (TileSize * 0.88f)),
            TileSize * 0.30f,
            new UiColor(12, 20, 14, 110),
            12);
        var PlayerRect = new UiRect(PlayerX, PlayerY - (TileSize * 0.08f), TileSize, TileSize);
        if (TrainerTex.TextureId > 0)
        {
            var Row = State.Facing switch
            {
                PocketDirection.Down => 0,
                PocketDirection.Up => 1,
                PocketDirection.Left => 2,
                _ => 3,
            };
            var Col = State.Facing == PocketDirection.Right
                ? (State.WalkFrame > 0 ? 1 : 0)
                : State.WalkFrame;
            var Uv = new UiRect(Col * 0.25f, Row * 0.25f, 0.25f, 0.25f);
            DrawList.AddImage(PlayerRect, TrainerTex.TextureId, UiColor.White, Uv);
        }
        else
        {
            DrawList.AddRoundedRectFilled(PlayerRect, new UiColor(232, 62, 68, 255), UiCornerRadius.All(4.0f));
        }

        // Crisp map frame border
        DrawList.AddRoundedRectBorder(
            new UiRect(OriginX, OriginY, MapPixelW, MapPixelH),
            new UiBorderSpec(2.0f, new UiColor(58, 78, 102, 255)),
            UiCornerRadius.All(2.0f));
    }

    private void PaintBattleStage(UiCanvasDrawList DrawList, UiRect Bounds, PocketGameState State)
    {
        var Wild = State.WildMonster!;
        var Player = State.ActiveMonster;

        // Sky & sunlit meadow gradient battle stage
        DrawList.AddLinearGradientFilled(
            Bounds,
            new UiColor(96, 178, 236, 255),
            new UiColor(186, 232, 196, 255),
            90.0f,
            UiCornerRadius.Zero);

        var GroundRect = new UiRect(Bounds.X, Bounds.Y + (Bounds.Height * 0.54f), Bounds.Width, Bounds.Height * 0.46f);
        DrawList.AddLinearGradientFilled(
            GroundRect,
            new UiColor(112, 194, 102, 255),
            new UiColor(64, 134, 72, 255),
            90.0f,
            UiCornerRadius.Zero);

        // Enemy platform (upper right)
        var EnemyCx = Bounds.X + (Bounds.Width * 0.72f);
        var EnemyCy = Bounds.Y + (Bounds.Height * 0.42f);
        var EnemyPlatW = MathF.Min(260.0f, Bounds.Width * 0.28f);
        var EnemyPlatH = MathF.Min(64.0f, Bounds.Height * 0.14f);
        DrawList.AddRoundedRectFilled(
            new UiRect(EnemyCx - (EnemyPlatW * 0.5f), EnemyCy + 28.0f, EnemyPlatW, EnemyPlatH),
            new UiColor(82, 156, 78, 235),
            UiCornerRadius.All(EnemyPlatH * 0.5f));
        DrawList.AddRoundedRectBorder(
            new UiRect(EnemyCx - (EnemyPlatW * 0.5f), EnemyCy + 28.0f, EnemyPlatW, EnemyPlatH),
            new UiBorderSpec(2.0f, new UiColor(172, 234, 146, 220)),
            UiCornerRadius.All(EnemyPlatH * 0.5f));

        // Player platform (lower left)
        var PlayerCx = Bounds.X + (Bounds.Width * 0.27f);
        var PlayerCy = Bounds.Y + (Bounds.Height * 0.72f);
        var PlayerPlatW = MathF.Min(300.0f, Bounds.Width * 0.32f);
        var PlayerPlatH = MathF.Min(72.0f, Bounds.Height * 0.16f);
        DrawList.AddRoundedRectFilled(
            new UiRect(PlayerCx - (PlayerPlatW * 0.5f), PlayerCy + 22.0f, PlayerPlatW, PlayerPlatH),
            new UiColor(62, 128, 66, 235),
            UiCornerRadius.All(PlayerPlatH * 0.5f));
        DrawList.AddRoundedRectBorder(
            new UiRect(PlayerCx - (PlayerPlatW * 0.5f), PlayerCy + 22.0f, PlayerPlatW, PlayerPlatH),
            new UiBorderSpec(2.0f, new UiColor(156, 224, 134, 220)),
            UiCornerRadius.All(PlayerPlatH * 0.5f));

        // Enemy monster portrait
        var SpriteSize = Math.Clamp(Bounds.Height * 0.34f, 112.0f, 176.0f);
        var EnemyBob = MathF.Sin(State.ElapsedSeconds * 3.4f) * 5.0f;
        var EnemyShakeX = State.EnemyHitShake > 0.0f ? MathF.Sin(State.ElapsedSeconds * 55.0f) * 10.0f * State.EnemyHitShake : 0.0f;
        var EnemyTint = State.EnemyHitShake > 0.35f ? new UiColor(255, 160, 160, 255) : UiColor.White;
        var EnemyRect = new UiRect(
            EnemyCx - (SpriteSize * 0.5f) + EnemyShakeX,
            EnemyCy - (SpriteSize * 0.58f) + EnemyBob,
            SpriteSize,
            SpriteSize);
        DrawMonsterSprite(DrawList, EnemyRect, Wild.Species.PortraitTextureUri, EnemyTint);

        // Player monster portrait
        var PlayerBob = MathF.Sin((State.ElapsedSeconds * 3.0f) + 1.4f) * 4.0f;
        var PlayerShakeX = State.PlayerHitShake > 0.0f ? MathF.Sin(State.ElapsedSeconds * 55.0f) * 10.0f * State.PlayerHitShake : 0.0f;
        var PlayerTint = State.PlayerHitShake > 0.35f ? new UiColor(255, 160, 160, 255) : UiColor.White;
        var PlayerSpriteSize = SpriteSize * 1.08f;
        var PlayerRect = new UiRect(
            PlayerCx - (PlayerSpriteSize * 0.5f) + PlayerShakeX,
            PlayerCy - (PlayerSpriteSize * 0.58f) + PlayerBob,
            PlayerSpriteSize,
            PlayerSpriteSize);
        DrawMonsterSprite(DrawList, PlayerRect, Player.Species.PortraitTextureUri, PlayerTint);

        // Pocket Ball capture arc animation
        if (State.IsBallThrowing)
        {
            var BallTex = Host?.ResolveTexture(PocketBallUri) ?? default;
            if (BallTex.TextureId > 0)
            {
                var T = State.BallThrowProgress;
                var Bx = PlayerCx + ((EnemyCx - PlayerCx) * T);
                var By = PlayerCy + ((EnemyCy - PlayerCy) * T) - (MathF.Sin(T * MathF.PI) * 120.0f);
                DrawList.AddImage(new UiRect(Bx - 24.0f, By - 24.0f, 48.0f, 48.0f), BallTex.TextureId, UiColor.White);
            }
        }

        // Enemy Status Plate (top-left, offset below Editor viewport toolbar)
        var CardW = MathF.Min(310.0f, Bounds.Width * 0.34f);
        DrawBattleStatusCard(
            DrawList,
            new UiRect(Bounds.X + 26.0f, Bounds.Y + 58.0f, CardW, 84.0f),
            Wild,
            IsPlayer: false);

        // Player Status Plate (bottom-right)
        DrawBattleStatusCard(
            DrawList,
            new UiRect(Bounds.Right - CardW - 26.0f, Bounds.Bottom - 114.0f, CardW, 96.0f),
            Player,
            IsPlayer: true);
    }

    private void DrawMonsterSprite(UiCanvasDrawList DrawList, UiRect Rect, string TextureUri, UiColor Tint)
    {
        var Tex = Host?.ResolveTexture(TextureUri) ?? default;
        if (Tex.TextureId > 0)
        {
            DrawList.AddImage(Rect, Tex.TextureId, Tint);
        }
        else
        {
            DrawList.AddRoundedRectFilled(Rect, new UiColor(240, 180, 60, 220), UiCornerRadius.All(16.0f));
        }
    }

    private static void DrawBattleStatusCard(
        UiCanvasDrawList DrawList,
        UiRect CardRect,
        PocketMonsterInstance Monster,
        bool IsPlayer)
    {
        DrawList.AddRoundedRectFilled(CardRect, new UiColor(20, 28, 42, 236), UiCornerRadius.All(10.0f));
        DrawList.AddRoundedRectBorder(
            CardRect,
            new UiBorderSpec(2.0f, IsPlayer ? new UiColor(234, 179, 8, 255) : new UiColor(94, 164, 240, 255)),
            UiCornerRadius.All(10.0f));

        var NameRect = new UiRect(CardRect.X + 14.0f, CardRect.Y + 8.0f, CardRect.Width - 110.0f, 24.0f);
        DrawList.AddText(
            NameRect,
            $"{Monster.Species.DisplayName}  Lv.{Monster.Level}",
            UiFontRole.Bold,
            15.0f,
            new UiColor(246, 250, 255, 255),
            UiTextAlignment.Left,
            UiVerticalAlignment.Center);

        var ElemBadge = new UiRect(CardRect.Right - 72.0f, CardRect.Y + 10.0f, 58.0f, 20.0f);
        DrawList.AddRoundedRectFilled(ElemBadge, ElementBadgeColor(Monster.Species.Element), UiCornerRadius.All(4.0f));
        DrawList.AddText(
            ElemBadge,
            PocketGameState.FormatElement(Monster.Species.Element) + "系",
            UiFontRole.Bold,
            11.0f,
            UiColor.White,
            UiTextAlignment.Center,
            UiVerticalAlignment.Center);

        // HP bar
        var BarBg = new UiRect(CardRect.X + 14.0f, CardRect.Y + 40.0f, CardRect.Width - 28.0f, 14.0f);
        DrawList.AddRoundedRectFilled(BarBg, new UiColor(42, 52, 68, 255), UiCornerRadius.All(4.0f));
        var Ratio = Math.Clamp((float)Monster.CurrentHp / Math.Max(1, Monster.MaxHp), 0.0f, 1.0f);
        if (Ratio > 0.0f)
        {
            var HpColor = Ratio > 0.5f
                ? new UiColor(52, 211, 128, 255)
                : (Ratio > 0.22f ? new UiColor(250, 204, 48, 255) : new UiColor(239, 68, 68, 255));
            DrawList.AddRoundedRectFilled(
                new UiRect(BarBg.X, BarBg.Y, BarBg.Width * Ratio, BarBg.Height),
                HpColor,
                UiCornerRadius.All(4.0f));
        }

        var HpTextRect = new UiRect(CardRect.X + 14.0f, CardRect.Y + 58.0f, CardRect.Width - 28.0f, 18.0f);
        DrawList.AddText(
            HpTextRect,
            $"HP {Monster.CurrentHp} / {Monster.MaxHp}",
            UiFontRole.Bold,
            12.0f,
            new UiColor(214, 226, 240, 255),
            UiTextAlignment.Right,
            UiVerticalAlignment.Center);

        if (IsPlayer)
        {
            var ExpBg = new UiRect(CardRect.X + 14.0f, CardRect.Bottom - 14.0f, CardRect.Width - 28.0f, 6.0f);
            DrawList.AddRoundedRectFilled(ExpBg, new UiColor(36, 46, 62, 255), UiCornerRadius.All(3.0f));
            var ExpRatio = Math.Clamp((float)Monster.Exp / Math.Max(1, Monster.NextLevelExp), 0.0f, 1.0f);
            if (ExpRatio > 0.0f)
            {
                DrawList.AddRoundedRectFilled(
                    new UiRect(ExpBg.X, ExpBg.Y, ExpBg.Width * ExpRatio, ExpBg.Height),
                    new UiColor(56, 189, 248, 255),
                    UiCornerRadius.All(3.0f));
            }
        }
    }

    private static void DrawWorldTag(UiCanvasDrawList DrawList, float X, float Y, float Width, string Text, UiColor Bg)
    {
        var Rect = new UiRect(X, Y, MathF.Max(68.0f, Width), 18.0f);
        DrawList.AddRoundedRectFilled(Rect, Bg, UiCornerRadius.All(4.0f));
        DrawList.AddText(Rect, Text, UiFontRole.Bold, 10.5f, UiColor.White, UiTextAlignment.Center, UiVerticalAlignment.Center);
    }

    private static UiColor ElementBadgeColor(PocketElement Element)
    {
        return Element switch
        {
            PocketElement.Fire => new UiColor(224, 82, 42, 255),
            PocketElement.Water => new UiColor(46, 138, 224, 255),
            PocketElement.Grass => new UiColor(58, 168, 76, 255),
            PocketElement.Electric => new UiColor(214, 168, 24, 255),
            _ => new UiColor(102, 114, 132, 255),
        };
    }

    private static UiColor FallbackTileColor(int Tile)
    {
        return Tile switch
        {
            2 => new UiColor(52, 138, 66, 255),
            3 => new UiColor(212, 182, 130, 255),
            4 => new UiColor(56, 140, 218, 255),
            6 => new UiColor(36, 104, 54, 255),
            _ => new UiColor(108, 194, 96, 255),
        };
    }
}
