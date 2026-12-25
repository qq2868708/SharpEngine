using SharpEngine.UI;

namespace UiShowcase.Runtime;

[UiBehavior("showcase.inventory-drag", "Inventory Item Drag", "DragDrop")]
public sealed partial class InventoryItemDragBehavior : UiBehaviorBase
{
    public const string PayloadKind = "showcase.inventory-item";

    [UiProperty(Name = "itemId")]
    public string ItemId
    {
        get;
        set;
    } = string.Empty;

    [UiProperty(Name = "itemName")]
    public string ItemName
    {
        get;
        set;
    } = "Gear Item";

    [UiProperty(Name = "slotKind")]
    public string SlotKind
    {
        get;
        set;
    } = "Weapon";

    [UiProperty(Name = "power")]
    public int Power
    {
        get;
        set;
    } = 180;

    [UiProperty(Name = "rarityHex")]
    public string RarityHex
    {
        get;
        set;
    } = "#22D3EEFF";

    [UiIgnore]
    public InventoryItemEntry? BoundItem
    {
        get;
        set;
    }

    public int CompletedDropCount
    {
        get;
        private set;
    }

    protected override UiDragPayload? TryBeginDrag(float X, float Y)
    {
        var Entry = BoundItem ?? new InventoryItemEntry(
            string.IsNullOrWhiteSpace(ItemId) ? "quick-" + SlotKind.ToLowerInvariant() : ItemId,
            ItemName,
            SlotKind,
            "Epic",
            Power,
            SlotKind,
            RarityHex,
            $"{ItemName} (+{Power} PWR)");
        var Accent = UiColor.Parse(Entry.RarityColorHex, new UiColor(34, 211, 238, 255));
        return new UiDragPayload(
            PayloadKind,
            Entry,
            $"{Entry.Name} [{Entry.SlotKind}]",
            Owner,
            Accent);
    }

    protected override void OnDragCompleted(UiDragPayload Payload, bool Accepted)
    {
        if (Accepted)
        {
            CompletedDropCount++;
        }
    }
}

[UiBehavior("showcase.equipment-drop", "Equipment Slot Drop", "DragDrop")]
public sealed partial class EquipmentSlotDropBehavior : UiBehaviorBase
{
    [UiProperty(Name = "slotKind")]
    public string SlotKind
    {
        get;
        set;
    } = "Weapon";

    public event Action<string, InventoryItemEntry>? ItemEquipped;

    public int DropAcceptedCount
    {
        get;
        private set;
    }

    protected override bool CanAcceptDrop(UiDragPayload Payload)
    {
        if (!string.Equals(Payload.Kind, InventoryItemDragBehavior.PayloadKind, StringComparison.Ordinal))
        {
            return false;
        }
        var Entry = Payload.Data as InventoryItemEntry;
        if (Entry is null)
        {
            return false;
        }
        return string.Equals(Entry.SlotKind, SlotKind, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(SlotKind, "Any", StringComparison.OrdinalIgnoreCase);
    }

    protected override void OnDragHoverChanged(UiDragPayload? Payload, bool IsHovered)
    {
        var TargetOwner = Owner;
        if (TargetOwner is null)
        {
            return;
        }
        if (IsHovered && Payload is not null)
        {
            TargetOwner.AnimatedBorderColor = new UiColor(16, 185, 129, 255);
            TargetOwner.RenderScale = 1.02f;
        }
        else
        {
            TargetOwner.AnimatedBorderColor = null;
            TargetOwner.RenderScale = 1.0f;
        }
        TargetOwner.InvalidatePaint();
    }

    protected override bool OnDrop(UiDragPayload Payload, float X, float Y)
    {
        if (!CanAcceptDrop(Payload))
        {
            return false;
        }
        var Entry = Payload.Data as InventoryItemEntry;
        if (Entry is null)
        {
            return false;
        }
        DropAcceptedCount++;
        if (Owner is not null)
        {
            Owner.AnimatedBorderColor = null;
            Owner.RenderScale = 1.0f;
            Owner.InvalidatePaint();
        }
        ItemEquipped?.Invoke(SlotKind, Entry);
        return true;
    }
}
