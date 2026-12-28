namespace PocketMonsters2D.Runtime;

public enum PocketElement
{
    Normal = 0,
    Fire = 1,
    Water = 2,
    Grass = 3,
    Electric = 4,
}

public enum PocketDirection
{
    Down = 0,
    Up = 1,
    Left = 2,
    Right = 3,
}

public enum PocketMode
{
    Overworld = 0,
    Battle = 1,
}

public enum PocketSoundKind
{
    Beep = 0,
    Encounter = 1,
    Attack = 2,
    Capture = 3,
}

public sealed record PocketMove(string Name, PocketElement Element, int Power);

public sealed record PocketSpecies(
    string Id,
    string DisplayName,
    PocketElement Element,
    string PortraitTextureUri,
    int BaseHp,
    int BaseAttack,
    PocketMove PrimaryMove,
    PocketMove SecondaryMove);

public sealed class PocketMonsterInstance
{
    public PocketMonsterInstance(PocketSpecies Species, int Level)
    {
        this.Species = Species;
        this.Level = Math.Max(1, Level);
        MaxHp = Species.BaseHp + (this.Level * 3);
        CurrentHp = MaxHp;
        Attack = Species.BaseAttack + (this.Level * 2);
        Exp = 0;
        NextLevelExp = this.Level * 25;
    }

    public PocketSpecies Species
    {
        get;
    }

    public int Level
    {
        get;
        private set;
    }

    public int MaxHp
    {
        get;
        private set;
    }

    public int CurrentHp
    {
        get;
        set;
    }

    public int Attack
    {
        get;
        private set;
    }

    public int Exp
    {
        get;
        private set;
    }

    public int NextLevelExp
    {
        get;
        private set;
    }

    public bool IsFainted
    {
        get
        {
            return CurrentHp <= 0;
        }
    }

    public void HealFull()
    {
        CurrentHp = MaxHp;
    }

    public bool GainExp(int Amount)
    {
        Exp += Math.Max(0, Amount);
        var LeveledUp = false;
        while (Exp >= NextLevelExp)
        {
            Exp -= NextLevelExp;
            Level++;
            MaxHp += 4;
            Attack += 2;
            CurrentHp = Math.Min(MaxHp, CurrentHp + 4);
            NextLevelExp = Level * 25;
            LeveledUp = true;
        }
        return LeveledUp;
    }
}

public sealed record PocketNpc(string Name, int TileX, int TileY, int SpriteCol, string Dialogue, bool HealsParty);

public sealed class PocketGameState
{
    public const int MapWidth = 20;
    public const int MapHeight = 14;

    // Tile codes:
    // 0=Grass, 1=Flowers, 2=TallGrass(Encounter), 3=Path, 4=Water, 5=Fence, 6=Tree, 7=Sign,
    // 8=RedRoof, 9=RedRoofCrest, 10=BlueRoof, 11=WallWindow, 12=Door, 13=HealPad, 14=Plaza
    private static readonly int[,] TownMap =
    {
        { 6, 6, 6, 6, 6, 6, 6, 6, 2, 2, 2, 2, 6, 6, 6, 6, 6, 6, 6, 6 },
        { 6, 2, 2, 2, 2, 1, 0, 0, 2, 2, 2, 2, 0, 1, 2, 2, 2, 2, 2, 6 },
        { 6, 2, 2, 2, 2, 0, 8, 9, 8, 0, 0, 10, 10, 10, 0, 2, 2, 2, 2, 6 },
        { 6, 2, 2, 2, 0, 0, 11, 12, 11, 0, 0, 11, 12, 11, 0, 0, 2, 2, 2, 6 },
        { 6, 1, 0, 0, 0, 14, 14, 13, 14, 0, 0, 14, 14, 14, 0, 0, 0, 1, 0, 6 },
        { 6, 0, 5, 5, 0, 3, 3, 3, 3, 3, 3, 3, 3, 3, 3, 0, 5, 5, 0, 6 },
        { 6, 0, 0, 0, 0, 3, 0, 7, 0, 3, 0, 0, 0, 0, 3, 0, 0, 0, 0, 6 },
        { 6, 1, 0, 0, 0, 3, 0, 0, 0, 3, 0, 1, 0, 0, 3, 0, 2, 2, 2, 6 },
        { 6, 0, 4, 4, 4, 3, 3, 3, 3, 3, 0, 2, 2, 2, 3, 0, 2, 2, 2, 6 },
        { 6, 0, 4, 4, 4, 0, 0, 1, 0, 3, 0, 2, 2, 2, 3, 0, 2, 2, 2, 6 },
        { 6, 0, 4, 4, 4, 0, 2, 2, 2, 3, 3, 3, 3, 3, 3, 0, 1, 0, 0, 6 },
        { 6, 1, 0, 0, 0, 0, 2, 2, 2, 2, 0, 0, 5, 5, 5, 0, 0, 1, 0, 6 },
        { 6, 0, 1, 0, 0, 0, 2, 2, 2, 2, 1, 0, 0, 0, 0, 0, 0, 0, 0, 6 },
        { 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6, 6 },
    };

    public static readonly PocketSpecies[] SpeciesCatalog =
    [
        new(
            "blazekit",
            "炎爪猫",
            PocketElement.Fire,
            "project://textures/monster-blazekit",
            16,
            10,
            new PocketMove("火花冲击", PocketElement.Fire, 42),
            new PocketMove("利爪猛击", PocketElement.Normal, 32)),
        new(
            "aquafin",
            "碧浪鳍",
            PocketElement.Water,
            "project://textures/monster-aquafin",
            18,
            9,
            new PocketMove("水枪喷射", PocketElement.Water, 42),
            new PocketMove("尾鳍拍打", PocketElement.Normal, 32)),
        new(
            "leafling",
            "芽叶兔",
            PocketElement.Grass,
            "project://textures/monster-leafling",
            17,
            9,
            new PocketMove("飞叶快刀", PocketElement.Grass, 42),
            new PocketMove("草跃撞击", PocketElement.Normal, 32)),
        new(
            "voltspark",
            "雷电鼠",
            PocketElement.Electric,
            "project://textures/monster-voltspark",
            15,
            11,
            new PocketMove("十万电弧", PocketElement.Electric, 44),
            new PocketMove("电光一闪", PocketElement.Normal, 34)),
    ];

    private readonly List<PocketMonsterInstance> PartyList = new();
    private readonly HashSet<string> CaughtSpeciesIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<PocketNpc> NpcList = new();
    private readonly Random EncounterRandom = new(20261228);

    private int ActivePartyIndexValue;
    private int PocketBallsValue = 10;
    private int StepsInGrass;
    private int RevisionValue = 1;

    private int PlayerTileXValue = 9;
    private int PlayerTileYValue = 6;
    private int TargetTileX = 9;
    private int TargetTileY = 6;
    private bool IsMovingValue;
    private float MoveProgressValue;
    private int StepParity;
    private PocketDirection FacingValue = PocketDirection.Down;

    private PocketMode ModeValue = PocketMode.Overworld;
    private PocketMonsterInstance? WildMonsterValue;
    private float EnemyTurnDelayTimer;
    private bool EnemyTurnPending;
    private float BattleEndDelayTimer;
    private bool BattleEndPending;
    private float EncounterFlashTimer;
    private float EnemyHitTimer;
    private float PlayerHitTimer;
    private float BallThrowTimer;
    private float ElapsedSecondsValue;

    private string NarrationValue = "欢迎来到青草镇！使用 WASD/方向键 探索，走入深绿色高草丛遭遇野生精灵。";
    private string SubHintValue = "按 E/Space 与博士或治疗师对话 · 点击右侧按钮可直接触发遇敌、治疗或切换首发精灵";

    public event Action<PocketSoundKind>? SoundRequested;

    public PocketGameState()
    {
        PartyList.Add(new PocketMonsterInstance(SpeciesCatalog[0], 5));
        PartyList.Add(new PocketMonsterInstance(SpeciesCatalog[1], 5));
        CaughtSpeciesIds.Add(SpeciesCatalog[0].Id);
        CaughtSpeciesIds.Add(SpeciesCatalog[1].Id);

        NpcList.Add(new PocketNpc(
            "青木博士",
            12,
            4,
            2,
            "青木博士：属性克制是致胜关键！火克草、草克水、水克火、电克水。快去高草丛收服芽叶兔和雷电鼠吧！",
            HealsParty: false));
        NpcList.Add(new PocketNpc(
            "乔伊治疗师",
            7,
            4,
            3,
            "乔伊治疗师：辛苦了！你的所有精灵已经恢复至满血状态，祝旅途愉快！",
            HealsParty: true));
    }

    public int Revision
    {
        get
        {
            return RevisionValue;
        }
    }

    public PocketMode Mode
    {
        get
        {
            return ModeValue;
        }
    }

    public IReadOnlyList<PocketMonsterInstance> Party
    {
        get
        {
            return PartyList;
        }
    }

    public PocketMonsterInstance ActiveMonster
    {
        get
        {
            return PartyList[Math.Clamp(ActivePartyIndexValue, 0, PartyList.Count - 1)];
        }
    }

    public PocketMonsterInstance? WildMonster
    {
        get
        {
            return WildMonsterValue;
        }
    }

    public IReadOnlyList<PocketNpc> Npcs
    {
        get
        {
            return NpcList;
        }
    }

    public int CaughtSpeciesCount
    {
        get
        {
            return CaughtSpeciesIds.Count;
        }
    }

    public int PocketBalls
    {
        get
        {
            return PocketBallsValue;
        }
    }

    public float PlayerRenderX
    {
        get
        {
            if (!IsMovingValue)
            {
                return PlayerTileXValue;
            }
            return PlayerTileXValue + ((TargetTileX - PlayerTileXValue) * MoveProgressValue);
        }
    }

    public float PlayerRenderY
    {
        get
        {
            if (!IsMovingValue)
            {
                return PlayerTileYValue;
            }
            return PlayerTileYValue + ((TargetTileY - PlayerTileYValue) * MoveProgressValue);
        }
    }

    public int PlayerTileX
    {
        get
        {
            return PlayerTileXValue;
        }
    }

    public int PlayerTileY
    {
        get
        {
            return PlayerTileYValue;
        }
    }

    public PocketDirection Facing
    {
        get
        {
            return FacingValue;
        }
    }

    public int WalkFrame
    {
        get
        {
            if (!IsMovingValue)
            {
                return 0;
            }
            return (StepParity & 1) == 0 ? 1 : 3;
        }
    }

    public float ElapsedSeconds
    {
        get
        {
            return ElapsedSecondsValue;
        }
    }

    public float EncounterFlashAlpha
    {
        get
        {
            return Math.Clamp(EncounterFlashTimer / 0.35f, 0.0f, 1.0f);
        }
    }

    public float EnemyHitShake
    {
        get
        {
            return Math.Clamp(EnemyHitTimer / 0.30f, 0.0f, 1.0f);
        }
    }

    public float PlayerHitShake
    {
        get
        {
            return Math.Clamp(PlayerHitTimer / 0.30f, 0.0f, 1.0f);
        }
    }

    public float BallThrowProgress
    {
        get
        {
            return BallThrowTimer > 0.0f ? 1.0f - Math.Clamp(BallThrowTimer / 0.55f, 0.0f, 1.0f) : 0.0f;
        }
    }

    public bool IsBallThrowing
    {
        get
        {
            return BallThrowTimer > 0.0f;
        }
    }

    public string Narration
    {
        get
        {
            return NarrationValue;
        }
    }

    public string SubHint
    {
        get
        {
            return SubHintValue;
        }
    }

    public static int GetTile(int X, int Y)
    {
        if (X < 0 || X >= MapWidth || Y < 0 || Y >= MapHeight)
        {
            return 6;
        }
        return TownMap[Y, X];
    }

    public void Tick(float DeltaSeconds)
    {
        var Dt = Math.Clamp(DeltaSeconds, 0.0f, 0.05f);
        ElapsedSecondsValue += Dt;
        var VisualChanged = false;

        if (EncounterFlashTimer > 0.0f)
        {
            EncounterFlashTimer = MathF.Max(0.0f, EncounterFlashTimer - Dt);
            VisualChanged = true;
        }
        if (EnemyHitTimer > 0.0f)
        {
            EnemyHitTimer = MathF.Max(0.0f, EnemyHitTimer - Dt);
            VisualChanged = true;
        }
        if (PlayerHitTimer > 0.0f)
        {
            PlayerHitTimer = MathF.Max(0.0f, PlayerHitTimer - Dt);
            VisualChanged = true;
        }
        if (BallThrowTimer > 0.0f)
        {
            BallThrowTimer = MathF.Max(0.0f, BallThrowTimer - Dt);
            VisualChanged = true;
        }

        if (ModeValue == PocketMode.Overworld && IsMovingValue)
        {
            MoveProgressValue += Dt * 5.8f;
            VisualChanged = true;
            if (MoveProgressValue >= 1.0f)
            {
                PlayerTileXValue = TargetTileX;
                PlayerTileYValue = TargetTileY;
                IsMovingValue = false;
                MoveProgressValue = 0.0f;
                OnArrivedAtTile(PlayerTileXValue, PlayerTileYValue);
            }
        }
        else if (ModeValue == PocketMode.Battle)
        {
            if (EnemyTurnPending)
            {
                EnemyTurnDelayTimer -= Dt;
                if (EnemyTurnDelayTimer <= 0.0f)
                {
                    EnemyTurnPending = false;
                    ExecuteEnemyTurn();
                    VisualChanged = true;
                }
            }
            if (BattleEndPending)
            {
                BattleEndDelayTimer -= Dt;
                if (BattleEndDelayTimer <= 0.0f)
                {
                    BattleEndPending = false;
                    ModeValue = PocketMode.Overworld;
                    WildMonsterValue = null;
                    NarrationValue = "回到了青草镇。继续探索高草丛或前往精灵中心治疗吧！";
                    SubHintValue = "按 E/Space 与博士或治疗师对话 · 点击右侧按钮可直接触发遇敌、治疗或切换首发精灵";
                    VisualChanged = true;
                }
            }
        }

        if (VisualChanged)
        {
            RevisionValue++;
        }
    }

    public bool TryStep(PocketDirection Direction)
    {
        if (ModeValue != PocketMode.Overworld || IsMovingValue)
        {
            return false;
        }

        FacingValue = Direction;
        var Dx = Direction == PocketDirection.Left ? -1 : (Direction == PocketDirection.Right ? 1 : 0);
        var Dy = Direction == PocketDirection.Up ? -1 : (Direction == PocketDirection.Down ? 1 : 0);
        var NextX = PlayerTileXValue + Dx;
        var NextY = PlayerTileYValue + Dy;

        if (!IsTileWalkable(NextX, NextY))
        {
            RevisionValue++;
            return false;
        }

        TargetTileX = NextX;
        TargetTileY = NextY;
        IsMovingValue = true;
        MoveProgressValue = 0.0f;
        StepParity++;
        RevisionValue++;
        return true;
    }

    public void InteractInOverworld()
    {
        if (ModeValue != PocketMode.Overworld)
        {
            return;
        }

        var Dx = FacingValue == PocketDirection.Left ? -1 : (FacingValue == PocketDirection.Right ? 1 : 0);
        var Dy = FacingValue == PocketDirection.Up ? -1 : (FacingValue == PocketDirection.Down ? 1 : 0);
        var FrontX = PlayerTileXValue + Dx;
        var FrontY = PlayerTileYValue + Dy;

        for (var Index = 0; Index < NpcList.Count; Index++)
        {
            var Npc = NpcList[Index];
            if ((Npc.TileX == FrontX && Npc.TileY == FrontY) ||
                (Math.Abs(Npc.TileX - PlayerTileXValue) + Math.Abs(Npc.TileY - PlayerTileYValue) <= 1))
            {
                if (Npc.HealsParty)
                {
                    HealAllParty();
                }
                NarrationValue = Npc.Dialogue;
                SoundRequested?.Invoke(PocketSoundKind.Beep);
                RevisionValue++;
                return;
            }
        }

        if (GetTile(FrontX, FrontY) == 7)
        {
            NarrationValue = "【青草镇路牌】北方：精灵中心 & 青木研究所 · 东西两侧：101号野生高草丛！";
            SoundRequested?.Invoke(PocketSoundKind.Beep);
            RevisionValue++;
            return;
        }

        NarrationValue = "周围微风拂过青草地……（靠近博士、治疗师或路牌按 E 交互）";
        SoundRequested?.Invoke(PocketSoundKind.Beep);
        RevisionValue++;
    }

    public void HealAllParty()
    {
        for (var Index = 0; Index < PartyList.Count; Index++)
        {
            PartyList[Index].HealFull();
        }
        if (PocketBallsValue < 10)
        {
            PocketBallsValue = 10;
        }
        NarrationValue = "精灵中心治疗完成！全队精灵已恢复满血，精灵球已补充至 10 颗。";
        SoundRequested?.Invoke(PocketSoundKind.Capture);
        RevisionValue++;
    }

    public void CycleActiveMonster()
    {
        if (PartyList.Count <= 1)
        {
            return;
        }
        for (var Offset = 1; Offset < PartyList.Count; Offset++)
        {
            var Candidate = (ActivePartyIndexValue + Offset) % PartyList.Count;
            if (!PartyList[Candidate].IsFainted)
            {
                ActivePartyIndexValue = Candidate;
                NarrationValue = ModeValue == PocketMode.Battle
                    ? $"就决定是你了，{ActiveMonster.Species.DisplayName} (Lv.{ActiveMonster.Level})！"
                    : $"已切换首发精灵为 {ActiveMonster.Species.DisplayName} (Lv.{ActiveMonster.Level})。";
                SoundRequested?.Invoke(PocketSoundKind.Beep);
                RevisionValue++;
                return;
            }
        }
    }

    public void TriggerWildEncounter(int? ForcedSpeciesIndex = null)
    {
        if (ModeValue == PocketMode.Battle)
        {
            return;
        }
        EnsureHealthyActiveMonster();

        var SpeciesIndex = ForcedSpeciesIndex.HasValue
            ? Math.Clamp(ForcedSpeciesIndex.Value, 0, SpeciesCatalog.Length - 1)
            : PickWildSpeciesIndex();
        var WildLevel = Math.Max(3, ActiveMonster.Level + EncounterRandom.Next(-1, 2));
        WildMonsterValue = new PocketMonsterInstance(SpeciesCatalog[SpeciesIndex], WildLevel);
        ModeValue = PocketMode.Battle;
        EnemyTurnPending = false;
        BattleEndPending = false;
        EncounterFlashTimer = 0.35f;
        NarrationValue = $"野生的 {WildMonsterValue.Species.DisplayName} (Lv.{WildMonsterValue.Level} · {FormatElement(WildMonsterValue.Species.Element)}) 跳出来了！";
        SubHintValue = "选择招式攻击（按键 1/2）、投掷精灵球（按键 3）或换宠/逃跑（按键 4）";
        SoundRequested?.Invoke(PocketSoundKind.Encounter);
        RevisionValue++;
    }

    private int PickWildSpeciesIndex()
    {
        var Candidate = EncounterRandom.Next(SpeciesCatalog.Length);
        if (string.Equals(SpeciesCatalog[Candidate].Id, ActiveMonster.Species.Id, StringComparison.OrdinalIgnoreCase))
        {
            Candidate = (Candidate + 2) % SpeciesCatalog.Length;
        }
        return Candidate;
    }

    public void ExecuteBattleMove(bool UsePrimaryMove)
    {
        if (ModeValue != PocketMode.Battle || WildMonsterValue is null || EnemyTurnPending || BattleEndPending)
        {
            return;
        }

        var Attacker = ActiveMonster;
        var Move = UsePrimaryMove ? Attacker.Species.PrimaryMove : Attacker.Species.SecondaryMove;
        var Mult = ElementEffectiveness(Move.Element, WildMonsterValue.Species.Element);
        var Damage = ComputeDamage(Attacker, Move, Mult);

        WildMonsterValue.CurrentHp = Math.Max(0, WildMonsterValue.CurrentHp - Damage);
        EnemyHitTimer = 0.30f;
        SoundRequested?.Invoke(PocketSoundKind.Attack);

        var EffectNote = Mult > 1.2f
            ? " 效果拔群！"
            : (Mult < 0.8f ? " 效果不太理想…" : string.Empty);

        if (WildMonsterValue.IsFainted)
        {
            var ExpGain = 14 + (WildMonsterValue.Level * 5);
            var Leveled = Attacker.GainExp(ExpGain);
            NarrationValue = $"{Attacker.Species.DisplayName} 使出【{Move.Name}】造成 {Damage} 点伤害！{EffectNote} 击败了野生 {WildMonsterValue.Species.DisplayName}，获得 {ExpGain} EXP{(Leveled ? $"并升至 Lv.{Attacker.Level}！" : "！")}";
            BattleEndPending = true;
            BattleEndDelayTimer = 1.45f;
            SoundRequested?.Invoke(PocketSoundKind.Capture);
        }
        else
        {
            NarrationValue = $"{Attacker.Species.DisplayName} 使出【{Move.Name}】造成 {Damage} 点伤害！{EffectNote}";
            EnemyTurnPending = true;
            EnemyTurnDelayTimer = 0.72f;
        }
        RevisionValue++;
    }

    public void ThrowPocketBall()
    {
        if (ModeValue != PocketMode.Battle || WildMonsterValue is null || EnemyTurnPending || BattleEndPending)
        {
            return;
        }
        if (PocketBallsValue <= 0)
        {
            NarrationValue = "精灵球用完了！返回精灵中心即可免费补充。";
            SoundRequested?.Invoke(PocketSoundKind.Beep);
            RevisionValue++;
            return;
        }

        PocketBallsValue--;
        BallThrowTimer = 0.55f;
        var HpRatio = (float)WildMonsterValue.CurrentHp / Math.Max(1, WildMonsterValue.MaxHp);
        var CatchChance = Math.Clamp(0.92f - (HpRatio * 0.52f), 0.35f, 0.96f);
        var Caught = EncounterRandom.NextDouble() <= CatchChance;

        if (Caught)
        {
            CaughtSpeciesIds.Add(WildMonsterValue.Species.Id);
            if (PartyList.Count < 6)
            {
                PartyList.Add(WildMonsterValue);
            }
            NarrationValue = $"太棒了！成功收服了 {WildMonsterValue.Species.DisplayName} (Lv.{WildMonsterValue.Level})！图鉴已收录 {CaughtSpeciesIds.Count}/{SpeciesCatalog.Length}。";
            BattleEndPending = true;
            BattleEndDelayTimer = 1.45f;
            SoundRequested?.Invoke(PocketSoundKind.Capture);
        }
        else
        {
            NarrationValue = $"啊呀，{WildMonsterValue.Species.DisplayName} 挣脱了精灵球！（先削弱血量捕获率更高）";
            EnemyTurnPending = true;
            EnemyTurnDelayTimer = 0.78f;
            SoundRequested?.Invoke(PocketSoundKind.Beep);
        }
        RevisionValue++;
    }

    public void RunFromBattle()
    {
        if (ModeValue != PocketMode.Battle || BattleEndPending)
        {
            return;
        }
        EnemyTurnPending = false;
        ModeValue = PocketMode.Overworld;
        WildMonsterValue = null;
        NarrationValue = "顺利逃离了野生精灵对战，回到青草镇！";
        SubHintValue = "按 E/Space 与博士或治疗师对话 · 点击右侧按钮可直接触发遇敌、治疗或切换首发精灵";
        SoundRequested?.Invoke(PocketSoundKind.Beep);
        RevisionValue++;
    }

    public void HandleActionSlot(int Slot)
    {
        if (ModeValue == PocketMode.Overworld)
        {
            if (Slot == 1)
            {
                TriggerWildEncounter();
            }
            else if (Slot == 2)
            {
                HealAllParty();
            }
            else if (Slot == 3)
            {
                CycleActiveMonster();
            }
            else if (Slot == 4)
            {
                InteractInOverworld();
            }
            return;
        }

        if (Slot == 1)
        {
            ExecuteBattleMove(UsePrimaryMove: true);
        }
        else if (Slot == 2)
        {
            ExecuteBattleMove(UsePrimaryMove: false);
        }
        else if (Slot == 3)
        {
            ThrowPocketBall();
        }
        else if (Slot == 4)
        {
            RunFromBattle();
        }
    }

    private void ExecuteEnemyTurn()
    {
        if (WildMonsterValue is null || WildMonsterValue.IsFainted)
        {
            return;
        }
        var Move = EncounterRandom.NextDouble() < 0.6
            ? WildMonsterValue.Species.PrimaryMove
            : WildMonsterValue.Species.SecondaryMove;
        var Mult = ElementEffectiveness(Move.Element, ActiveMonster.Species.Element);
        var Damage = ComputeDamage(WildMonsterValue, Move, Mult);

        ActiveMonster.CurrentHp = Math.Max(0, ActiveMonster.CurrentHp - Damage);
        PlayerHitTimer = 0.30f;
        SoundRequested?.Invoke(PocketSoundKind.Attack);

        if (ActiveMonster.IsFainted)
        {
            var NextHealthy = FindFirstHealthyPartyIndex();
            if (NextHealthy >= 0)
            {
                ActivePartyIndexValue = NextHealthy;
                NarrationValue = $"野生 {WildMonsterValue.Species.DisplayName} 使出【{Move.Name}】！自动派出 {ActiveMonster.Species.DisplayName} 继续迎战！";
            }
            else
            {
                HealAllParty();
                ModeValue = PocketMode.Overworld;
                WildMonsterValue = null;
                PlayerTileXValue = 7;
                PlayerTileYValue = 5;
                NarrationValue = "全队精灵失去战斗能力，已紧急送回青草镇精灵中心恢复满血！";
            }
        }
        else
        {
            var EffectNote = Mult > 1.2f ? " 效果拔群！" : (Mult < 0.8f ? " 效果不好…" : string.Empty);
            NarrationValue = $"野生 {WildMonsterValue.Species.DisplayName} 反击【{Move.Name}】造成 {Damage} 点伤害！{EffectNote} 轮到你行动了。";
        }
    }

    private void OnArrivedAtTile(int X, int Y)
    {
        var Tile = GetTile(X, Y);
        if (Tile == 13)
        {
            HealAllParty();
            return;
        }
        if (Tile == 2)
        {
            StepsInGrass++;
            if (StepsInGrass >= 2 && EncounterRandom.NextDouble() < 0.36)
            {
                StepsInGrass = 0;
                TriggerWildEncounter();
            }
        }
    }

    private bool IsTileWalkable(int X, int Y)
    {
        var Tile = GetTile(X, Y);
        if (Tile is 4 or 5 or 6 or 7 or 8 or 9 or 10 or 11 or 12)
        {
            return false;
        }
        for (var Index = 0; Index < NpcList.Count; Index++)
        {
            if (NpcList[Index].TileX == X && NpcList[Index].TileY == Y)
            {
                return false;
            }
        }
        return true;
    }

    private void EnsureHealthyActiveMonster()
    {
        if (!ActiveMonster.IsFainted)
        {
            return;
        }
        var Healthy = FindFirstHealthyPartyIndex();
        if (Healthy >= 0)
        {
            ActivePartyIndexValue = Healthy;
        }
        else
        {
            HealAllParty();
        }
    }

    private int FindFirstHealthyPartyIndex()
    {
        for (var Index = 0; Index < PartyList.Count; Index++)
        {
            if (!PartyList[Index].IsFainted)
            {
                return Index;
            }
        }
        return -1;
    }

    public static float ElementEffectiveness(PocketElement Attack, PocketElement Defense)
    {
        if (Attack == PocketElement.Fire && Defense == PocketElement.Grass)
        {
            return 1.75f;
        }
        if (Attack == PocketElement.Grass && Defense == PocketElement.Water)
        {
            return 1.75f;
        }
        if (Attack == PocketElement.Water && Defense == PocketElement.Fire)
        {
            return 1.75f;
        }
        if (Attack == PocketElement.Electric && Defense == PocketElement.Water)
        {
            return 1.75f;
        }
        if ((Attack == PocketElement.Fire && Defense == PocketElement.Water) ||
            (Attack == PocketElement.Water && Defense == PocketElement.Grass) ||
            (Attack == PocketElement.Grass && Defense == PocketElement.Fire) ||
            (Attack == PocketElement.Electric && Defense == PocketElement.Grass))
        {
            return 0.6f;
        }
        return 1.0f;
    }

    public static string FormatElement(PocketElement Element)
    {
        return Element switch
        {
            PocketElement.Fire => "火",
            PocketElement.Water => "水",
            PocketElement.Grass => "草",
            PocketElement.Electric => "电",
            _ => "普",
        };
    }

    private static int ComputeDamage(PocketMonsterInstance Attacker, PocketMove Move, float Multiplier)
    {
        var Raw = ((Attacker.Attack * 0.42f) + (Move.Power * 0.14f)) * Multiplier;
        return Math.Max(2, (int)MathF.Round(Raw));
    }
}
