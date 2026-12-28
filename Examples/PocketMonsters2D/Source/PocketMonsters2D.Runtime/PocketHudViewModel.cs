using SharpEngine.UI;

namespace PocketMonsters2D.Runtime;

[UiViewModel("pocket.game", 1)]
public sealed partial class PocketHudViewModel : UiViewModelBase
{
    private readonly PocketGameState State;

    private string ZoneTitleValue = "青草镇 · 101号草丛路";
    private string PartySummaryValue = string.Empty;
    private string NarrationTextValue = string.Empty;
    private string SubHintTextValue = string.Empty;
    private string Action1LabelValue = "进入草丛遇敌";
    private string Action2LabelValue = "精灵中心回血";
    private string Action3LabelValue = "切换首发精灵";
    private string Action4LabelValue = "交互 / 对话 [E]";
    private int CanvasRevisionValue;

    public PocketHudViewModel(PocketGameState State)
    {
        this.State = State;
        SyncFromState();
    }

    public string ZoneTitle
    {
        get
        {
            return ZoneTitleValue;
        }
        set
        {
            SetField(ref ZoneTitleValue, value);
        }
    }

    public string PartySummary
    {
        get
        {
            return PartySummaryValue;
        }
        set
        {
            SetField(ref PartySummaryValue, value);
        }
    }

    public string NarrationText
    {
        get
        {
            return NarrationTextValue;
        }
        set
        {
            SetField(ref NarrationTextValue, value);
        }
    }

    public string SubHintText
    {
        get
        {
            return SubHintTextValue;
        }
        set
        {
            SetField(ref SubHintTextValue, value);
        }
    }

    public string Action1Label
    {
        get
        {
            return Action1LabelValue;
        }
        set
        {
            SetField(ref Action1LabelValue, value);
        }
    }

    public string Action2Label
    {
        get
        {
            return Action2LabelValue;
        }
        set
        {
            SetField(ref Action2LabelValue, value);
        }
    }

    public string Action3Label
    {
        get
        {
            return Action3LabelValue;
        }
        set
        {
            SetField(ref Action3LabelValue, value);
        }
    }

    public string Action4Label
    {
        get
        {
            return Action4LabelValue;
        }
        set
        {
            SetField(ref Action4LabelValue, value);
        }
    }

    public int CanvasRevision
    {
        get
        {
            return CanvasRevisionValue;
        }
        set
        {
            SetField(ref CanvasRevisionValue, value);
        }
    }

    public void SyncFromState(int AnimationTick = 0)
    {
        var Lead = State.ActiveMonster;
        ZoneTitle = State.Mode == PocketMode.Battle
            ? "野生精灵对战中 · 101号草丛路"
            : "青草镇 · 101号草丛路";
        PartySummary =
            $"出战: {Lead.Species.DisplayName} Lv.{Lead.Level} ({Lead.CurrentHp}/{Lead.MaxHp} HP)  ·  队伍 {State.Party.Count}/6  ·  图鉴 {State.CaughtSpeciesCount}/{PocketGameState.SpeciesCatalog.Length}  ·  精灵球 x{State.PocketBalls}";
        NarrationText = State.Narration;
        SubHintText = State.SubHint;

        if (State.Mode == PocketMode.Battle)
        {
            var M1 = Lead.Species.PrimaryMove;
            var M2 = Lead.Species.SecondaryMove;
            Action1Label = $"[1] {M1.Name} ({PocketGameState.FormatElement(M1.Element)} {M1.Power})";
            Action2Label = $"[2] {M2.Name} ({PocketGameState.FormatElement(M2.Element)} {M2.Power})";
            Action3Label = $"[3] 投掷精灵球 (x{State.PocketBalls})";
            Action4Label = "[4] 逃跑 [Esc]";
        }
        else
        {
            Action1Label = "进入草丛遇敌 [1]";
            Action2Label = "精灵中心回血 [2]";
            Action3Label = "切换首发精灵 [3]";
            Action4Label = "交互 / 对话 [E]";
        }

        CanvasRevision = unchecked((State.Revision * 1024) + (AnimationTick & 1023));
    }

    [UiCommand("moveUp")]
    public void MoveUp()
    {
        State.TryStep(PocketDirection.Up);
        SyncFromState();
    }

    [UiCommand("moveDown")]
    public void MoveDown()
    {
        State.TryStep(PocketDirection.Down);
        SyncFromState();
    }

    [UiCommand("moveLeft")]
    public void MoveLeft()
    {
        State.TryStep(PocketDirection.Left);
        SyncFromState();
    }

    [UiCommand("moveRight")]
    public void MoveRight()
    {
        State.TryStep(PocketDirection.Right);
        SyncFromState();
    }

    [UiCommand("action1")]
    public void Action1()
    {
        State.HandleActionSlot(1);
        SyncFromState();
    }

    [UiCommand("action2")]
    public void Action2()
    {
        State.HandleActionSlot(2);
        SyncFromState();
    }

    [UiCommand("action3")]
    public void Action3()
    {
        State.HandleActionSlot(3);
        SyncFromState();
    }

    [UiCommand("action4")]
    public void Action4()
    {
        State.HandleActionSlot(4);
        SyncFromState();
    }
}
