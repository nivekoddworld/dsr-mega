using System.Numerics;
using DS1Mod.Core;
using DS1Mod.Core.Data;
using DS1Mod.Core.Memory;
using DS1Mod.Modding;
using DS1Mod.SDK;
using SoulsFormats;

namespace DS1Mod.BossTracker;

/// <summary>
/// Soul Registry — opens the game's native shop message panel (a large centred
/// text box) showing the full boss list with [x]/[ ] claimed markers.
///
/// The shop's empty-state body is Dialogue:30006 ("No items to purchase"). We
/// REPLACE that entry at install with a long reserved buffer (a replace keeps the
/// FMG entry count unchanged, avoiding the mid-range-insert crash), then overwrite
/// it in memory at runtime with the live registry before opening the shop.
/// </summary>
public sealed class BossTrackerMod : ModBase, IGamePatcher
{
    public override string Name => "Soul Registry";
    public override string Version => "1.4.0";
    public override string Author => "Samgr";

    private const int    TriggerFlag = 11815720;          // m18_01 section-5 (allocated)
    private const int    ShopMsgId   = 30006;             // Dialogue:30006 "No items to purchase"
    private const string ShopMarker  = "[[SOULREGISTRY-SHOP-1]]";
    private const int    ShopReserved = 900;              // room for the full list

    private IModContext? _ctx;
    private GameTextChannel? _shop;
    private int _itemId;

    public void Patch(IPatchContext ctx)
    {
        var g = new GamePatch(ctx);
        byte[] paramdefs = GetEmbeddedResource("paramdef.paramdefbnd.dcx");

        _itemId        = ctx.AllocateId(IdSpaces.EquipParamGoods);
        int effectId   = ctx.AllocateId(IdSpaces.SpEffectParam);
        int lotId      = ctx.AllocateId(IdSpaces.ItemLotParam);
        int getFlag    = ctx.AllocateId(IdSpaces.ItemObtainedFlags);
        int entityId   = ctx.AllocateId(IdSpaces.MsbEntities(MapIds.Firelink));
        int hideEvt    = ctx.AllocateId(IdSpaces.EmevdEvents(MapIds.Firelink));
        int triggerEvt = ctx.AllocateId(IdSpaces.EmevdEvents("common"));

        g.DefineSpEffect(paramdefs, new SpEffectDef { Id = effectId, DonorId = 110, Duration = 2.0f });
        g.DefineGoods(paramdefs, new ItemDef
        {
            Id = _itemId, DonorId = 384, SpEffectId = effectId,
            Name = "Soul Registry",
            Description = "A tome recording the souls of the fallen.",
            LongDesc = "Use to open the registry of great souls — a full account of which have been claimed.",
            MaxCount = 1, AllowQuickUse = true, IsConsume = false,
        });
        g.DefineLot(paramdefs, new LotDef
        {
            LotId = lotId, ItemId = _itemId, Category = LotCategory.Goods, Count = 1, OnceOnlyFlag = getFlag,
        });
        g.EditMsb(MapIds.Firelink, msb => msb.PlaceTreasure(
            lotId: lotId, position: new Vector3(-25.066f, -53.250f, 91.695f), entityId: entityId));
        g.EditEmevd(MapIds.Firelink, emevd =>
            emevd.DefineEvent(hideEvt, EMEVD.Event.RestBehaviorType.Default, ev => ev
                .WhenFlag(getFlag, FlagState.On)
                .SetObjectEnabled(entityId, EnabledState.Disabled)
                .End()));
        g.DefineItemTrigger("common", effectId, TriggerFlag, triggerEvt);

        // Replace the shop's empty-state body (Dialogue:30006) with a long buffer.
        g.EditBnd3Glob("msg", "menu.msgbnd.dcx", bnd =>
            Texts.Set(bnd, "Dialogue", ShopMsgId,
                ShopMarker + new string(' ', ShopReserved - ShopMarker.Length)));

        ctx.Log("[SoulRegistry] patch complete.");
    }

    public override void OnLoad(IModContext ctx)
    {
        _ctx  = ctx;
        _shop = GameMessages.CreateChannel(ShopMarker, ShopReserved);
        ctx.Hooks.RegisterItemUsed(_itemId, TriggerFlag);
        ctx.Hooks.ItemUsed += OnItemUsed;
        Console.WriteLine("[SoulRegistry] loaded.");
    }

    private void OnItemUsed(int goodsId)
    {
        if (_ctx is null || goodsId != _itemId) return;
        bool ok = _shop!.Write(BuildRegistry(), Console.WriteLine);
        Console.WriteLine($"[SoulRegistry] shop write={ok}, opening shop");
        GameUI.OpenShop();
        _ctx.Writer.SetEventFlag(TriggerFlag, false);
    }

    private string BuildRegistry()
    {
        var bosses = BossData.All
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Value))
            .OrderBy(kv => kv.Value).ToList();
        int killed = bosses.Count(b => _ctx!.Reader.GetEventFlag(b.Key));

        // Two columns so all bosses fit within the panel's height.
        string Cell((int Flag, string Name) b) =>
            (_ctx!.Reader.GetEventFlag(b.Flag) ? "[x] " : "[ ] ") + b.Name;

        var sb = new System.Text.StringBuilder();
        sb.Append($"Soul Registry  —  {killed} / {bosses.Count} claimed\n\n");
        int rows = (bosses.Count + 1) / 2;
        for (int i = 0; i < rows; i++)
        {
            string left = Cell((bosses[i].Key, bosses[i].Value)).PadRight(26);
            int r = i + rows;
            string right = r < bosses.Count ? Cell((bosses[r].Key, bosses[r].Value)) : "";
            sb.Append((left + right).TrimEnd()).Append('\n');
        }
        return sb.ToString();
    }

    private static byte[] GetEmbeddedResource(string name)
    {
        var asm = typeof(BossTrackerMod).Assembly;
        using var stream = asm.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource not found: {name}");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }
}
