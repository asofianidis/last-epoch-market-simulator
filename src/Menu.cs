using System;
using System.Linq;
using Il2Cpp;
using Il2CppLE.Data;
using Il2CppLE.Factions;
using Il2CppLE.Services.Bazaar;
using MarketSimulator.Market;
using MelonLoader;
using UnityEngine;

namespace MarketSimulator;

/// <summary>Market panel, toggled with F6. Edits the same preferences as MelonPreferences.cfg.</summary>
internal static class Menu
{
    private const float Width = 460f, RowHeight = 26f, Padding = 14f, DesignHeight = 1080f;
    private const int ListingsShown = 8;
    private const float NoticeSeconds = 6f;

    private static readonly Rect Panel = new(40f, 90f, Width, 900f);

    private static bool _visible, _pointerOver, _dirty, _drawErrorLogged;
    private static string _status = "";
    private static int _stallIndex;
    private static string _notice;
    private static float _noticeUntil;

    internal static void Notify(string message)
    {
        _notice = message;
        _noticeUntil = Time.unscaledTime + NoticeSeconds;
    }

    internal static void Update()
    {
        if (Input.GetKeyDown(KeyCode.F6) && !IsTyping())
        {
            _visible = !_visible;
            if (!_visible) Close();
        }

        BlockGameInput(_visible && (_pointerOver || GUIUtility.hotControl != 0));

        // Wait for the mouse release so dragging a slider doesn't write the file every frame.
        if (_dirty && GUIUtility.hotControl == 0)
        {
            Settings.Save();
            _dirty = false;
        }
    }

    internal static void Draw()
    {
        try
        {
            float scale = Math.Max(Screen.height / DesignHeight, 1f);
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));

            if (_notice != null && Time.unscaledTime < _noticeUntil) DrawNotice();
            if (!_visible) return;

            _pointerOver = Panel.Contains(Event.current.mousePosition);
            DrawPanel();
        }
        catch (Exception ex)
        {
            if (_drawErrorLogged) return;
            _drawErrorLogged = true;
            Mod.Log.Error($"Menu failed to draw: {ex.GetBaseException().Message}");
        }
    }

    private static void DrawNotice()
    {
        var rect = new Rect(Screen.width / GUI.matrix.m00 / 2f - 260f, 30f, 520f, 34f);
        Box(rect, new Color(0.08f, 0.07f, 0.03f, 0.92f));
        GUI.Label(new Rect(rect.x + 12f, rect.y + 7f, rect.width - 24f, 22f), _notice);
    }

    private static void DrawPanel()
    {
        Box(Panel, new Color(0.05f, 0.06f, 0.08f, 0.96f));
        float x = Panel.x + Padding, y = Panel.y + 10f, w = Width - Padding * 2f;

        GUI.Label(new Rect(x, y, w - 30f, RowHeight), "Market Simulator (offline Bazaar)");
        if (GUI.Button(new Rect(x + w - 26f, y, 26f, 24f), "X"))
        {
            _visible = false;
            Close();
            return;
        }
        y += RowHeight;

        if (!Mod.Active)
        {
            GUI.Label(new Rect(x, y, w, RowHeight * 2), Settings.Enabled.Value ? "Online play: the mod is off." : "The mod is switched off.");
            y += RowHeight * 2;
            Toggle(x, ref y, w, "Enable the simulated Bazaar", Settings.Enabled);
            return;
        }

        DrawGuildSection(x, ref y, w);
        y += 6f;
        DrawBazaarSection(x, ref y, w);
        y += 6f;
        DrawListings(x, ref y, w);
        y += 6f;
        DrawSettings(x, ref y, w);

        if (_status.Length > 0) GUI.Label(new Rect(x, Panel.yMax - RowHeight - 6f, w, RowHeight), _status);
    }

    private static void DrawGuildSection(float x, ref float y, float w)
    {
        var mg = GameAccess.MerchantsGuild();
        if (mg != null)
        {
            GUI.Label(new Rect(x, y, w, RowHeight), $"Merchant's Guild: rank {mg.Rank}, {mg.Favor:N0} favor");
            y += RowHeight;
            return;
        }

        GUI.Label(new Rect(x, y, w, RowHeight), "Not a member of the Merchant's Guild.");
        y += RowHeight;
        if (GUI.Button(new Rect(x, y, w, RowHeight), "Join the Merchant's Guild")) _status = JoinGuild();
        y += RowHeight + 2f;
    }

    private static string JoinGuild()
    {
        var factions = GameAccess.Factions();
        if (factions == null) return "Enter the world with a character first.";
        var can = factions.CanJoinFaction(FactionID.MerchantsGuild);
        if (!can.IsSuccess)
        {
            string reason = can.Error?.Message ?? "the game refused";
            Mod.Log.Msg($"Joining the Merchant's Guild refused: {reason}");
            return $"Can't join: {reason}. Leave the Circle of Fortune first if you're in it.";
        }
        factions.JoinFaction(FactionID.MerchantsGuild);
        Mod.Log.Msg("Joined the Merchant's Guild from the menu.");
        return "Joined the Merchant's Guild.";
    }

    private static void DrawBazaarSection(float x, ref float y, float w)
    {
        var stalls = (BazaarStallType[])Enum.GetValues(typeof(BazaarStallType));
        _stallIndex = (_stallIndex + stalls.Length) % stalls.Length;
        var stall = stalls[_stallIndex];

        GUI.Label(new Rect(x, y, w, RowHeight), $"Stall: {stall}  ({NpcMarket.Count(stall)} simulated listings)");
        y += RowHeight;
        if (GUI.Button(new Rect(x, y, 34f, RowHeight), "<")) _stallIndex--;
        if (GUI.Button(new Rect(x + 38f, y, 34f, RowHeight), ">")) _stallIndex++;
        if (GUI.Button(new Rect(x + 78f, y, 150f, RowHeight), "Open the Bazaar")) _status = OpenBazaar(stall);
        if (GUI.Button(new Rect(x + 232f, y, w - 232f, RowHeight), "Restock all stalls"))
        {
            MarketStore.ClearNpcListings();
            _status = "Simulated stock cleared; stalls refill with new items when opened.";
        }
        y += RowHeight + 2f;
    }

    private static string OpenBazaar(BazaarStallType stall)
    {
        if (GameAccess.MerchantsGuild() == null) return "Join the Merchant's Guild first.";
        var ui = UIBase.instance;
        if (ui == null) return "Enter the world with a character first.";
        ui.openBazaar(new Il2CppSystem.Nullable<BazaarStallType>(stall));
        _visible = false;
        Close();
        return "";
    }

    private static void DrawListings(float x, ref float y, float w)
    {
        var mine = MarketStore.Player.OrderByDescending(l => l.ListedAtUnix).ToList();
        int selling = mine.Count(l => l.State == (int)BazaarItemState.Unsold);
        int toRedeem = mine.Count(l => l.State == (int)BazaarItemState.Sold);
        var d = MarketStore.Data;
        GUI.Label(new Rect(x, y, w, RowHeight), $"Your listings: {selling} for sale, {toRedeem} sold and waiting to be redeemed");
        y += RowHeight;
        if (toRedeem > 0)
        {
            if (GUI.Button(new Rect(x, y, w, RowHeight), $"Redeem all sold items ({toRedeem})")) _status = BazaarServer.RedeemAll();
            y += RowHeight + 2f;
        }
        GUI.Label(new Rect(x, y, w, RowHeight), $"Lifetime: {d.LifetimeItemsSold} sold, {d.LifetimeGoldEarned:N0} gold earned, {d.LifetimeItemsBought} bought");
        y += RowHeight;

        foreach (var l in mine.Where(l => l.State == (int)BazaarItemState.Unsold).Take(ListingsShown))
        {
            string name = l.Facts.Name.Length > 26 ? l.Facts.Name[..25] + "…" : l.Facts.Name;
            GUI.Label(new Rect(x + 8f, y, w - 8f, RowHeight),
                $"{name}: {l.Price:N0} (fair ~{Pricing.MarketValue(l.Facts):N0}), {MarketClock.ChancePerHour(l):P0}/hr");
            y += RowHeight - 4f;
        }
        y += 4f;
    }

    private static void DrawSettings(float x, ref float y, float w)
    {
        Toggle(x, ref y, w, "Enable the simulated Bazaar", Settings.Enabled);
        IntSlider(x, ref y, w, "Listings per stall", Settings.ListingsPerStall, 5, 300);
        Slider(x, ref y, w, "Price multiplier", Settings.PriceMultiplierEntry, 0.1f, 10f);
        Slider(x, ref y, w, "Market speed (market hours per real hour)", Settings.MarketSpeedEntry, 0f, 100f);
        Slider(x, ref y, w, "Buyer demand", Settings.BuyerDemandEntry, 0f, 10f);
        Toggle(x, ref y, w, "Charge favor like online", Settings.ChargeFavor);
        Toggle(x, ref y, w, "Charge the listing tax on sales", Settings.ChargeListingTax);
        Toggle(x, ref y, w, "Require Merchant's Guild rank to buy", Settings.RequireRank);
        if (GUI.Button(new Rect(x, y, w, RowHeight), "Reset settings to defaults"))
        {
            Settings.ResetToDefaults();
            _dirty = true;
        }
        y += RowHeight;
    }

    // --- Widgets ---------------------------------------------------------------------------------------

    private static void Toggle(float x, ref float y, float w, string label, MelonPreferences_Entry<bool> entry)
    {
        bool value = GUI.Toggle(new Rect(x, y, w, RowHeight), entry.Value, " " + label);
        if (value != entry.Value)
        {
            entry.Value = value;
            _dirty = true;
        }
        y += RowHeight;
    }

    private static void Slider(float x, ref float y, float w, string label, MelonPreferences_Entry<float> entry, float min, float max)
    {
        GUI.Label(new Rect(x, y, w, RowHeight), $"{label}: {entry.Value:0.##}");
        y += RowHeight - 6f;
        float value = GUI.HorizontalSlider(new Rect(x, y + 4f, w, 16f), entry.Value, min, max);
        value = (float)Math.Round(value, value < 2f ? 2 : 1);
        if (Math.Abs(value - entry.Value) > 0.0001f)
        {
            entry.Value = value;
            _dirty = true;
        }
        y += RowHeight;
    }

    private static void IntSlider(float x, ref float y, float w, string label, MelonPreferences_Entry<int> entry, int min, int max)
    {
        GUI.Label(new Rect(x, y, w, RowHeight), $"{label}: {entry.Value}");
        y += RowHeight - 6f;
        int value = (int)Math.Round(GUI.HorizontalSlider(new Rect(x, y + 4f, w, 16f), entry.Value, min, max));
        if (value != entry.Value)
        {
            entry.Value = value;
            _dirty = true;
        }
        y += RowHeight;
    }

    private static void Box(Rect rect, Color color)
    {
        var previous = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = previous;
    }

    // --- Input ------------------------------------------------------------------------------------------

    private static bool _inputBlocked;

    private static void Close()
    {
        _pointerOver = false;
        BlockGameInput(false);
        if (_dirty)
        {
            Settings.Save();
            _dirty = false;
        }
    }

    // Without this, clicks on the panel also move the character. Re-applied while wanted,
    // because a scene change creates a new input manager with the flag reset.
    private static void BlockGameInput(bool block)
    {
        try
        {
            var input = EpochInputManager.instance;
            if (input == null)
            {
                _inputBlocked = false;
                return;
            }
            if (block)
            {
                input.forceDisableInput = true;
                _inputBlocked = true;
            }
            else if (_inputBlocked)
            {
                input.forceDisableInput = false;
                _inputBlocked = false;
            }
        }
        catch { /* never let a menu problem interrupt the game */ }
    }

    private static bool IsTyping()
    {
        try
        {
            var input = EpochInputManager.instance;
            return input != null && input.IsInputFieldActive;
        }
        catch { return false; }
    }
}
