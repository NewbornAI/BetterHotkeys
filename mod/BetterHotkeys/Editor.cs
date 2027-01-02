// In-game editor window (phase 3, minimal version). uGUI built at runtime, with the game's own font and sprites
// (ability / upgrade icons resolved by name through the game's loaded SpriteAtlases; HUD frame sprites by name).
// Opened with Editor.OpenKey in dow4.betterhotkeys.cfg (default Ctrl+Shift+F10). Every change is written to
// profile.json at once and applied live. While the window is open, the game's own input maps (except "UI")
// are switched off so key captures and clicks don't reach the battle; the battle itself keeps running.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.InputSystem;
using UnityEngine.U2D;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace BetterHotkeys;

public static class Editor
{
    internal static ConfigEntry<string> OpenKey;

    // In-game menu palette: neutral/warm charcoal, antique brass, ivory text, zero blue cast.
    private static readonly Color Bg = Hex("111111", 0.98f), Panel = Hex("161616"), Panel2 = Hex("1E1D1C"),
        Well = Hex("0E0E0E"), Line = Hex("2C2B28"), LineHi = Hex("423F39"),
        Gold = Hex("C9A24B"), GoldLight = Hex("DFC178"), Text = Hex("E8E3D9"), Dim = Hex("9C968B"), Warn = Hex("F08A4B"), Bad = Hex("E8523C"),
        BadBg = Hex("281310"), BadLine = Hex("993224"),
        GoldDark = Hex("2E2616"), HudGold = Hex("C9A24B"), Clear = new(0, 0, 0, 0);

    private static GameObject _root;
    private static RectTransform _body;
    private static TMP_FontAsset _font;
    private static TMP_FontAsset _headerFont;
    private static bool _visible;
    private static List<string> _noSlot = new();
    private static string _tab = "global";
    private static string _unit;          // unit identifier shown
    private static string _slot;          // selected card slot
    private const bool _scopeUnit = true; // settings are this unit's (an ability's key and settings per unit)
    private static Action<Chord, bool> _capture; // (chord, isModifierOnly)
    private static bool _captureModifier;
    private static string _captureLabel;
    private static string _testCaptured; // test-only: the last chord captured by TestCapture
    private static int _captureStartedFrame, _captureClosedFrame = -1;
    // The capture takes the side buttons only: Mouse 1-3 are never hotkeys (KeyNames.Bindable), so a click is a click.
    private static readonly MouseKey[] AllMouseKeys = { MouseKey.Back, MouseKey.Forward };
    private static readonly List<InputActionMap> _disabledMaps = new();

    public static bool Visible => _visible;

    private static string _badOpenKey;

    /// <summary>The key that opens the editor. The setting is free text (the cfg file, or a settings menu such as
    /// MCM) and is read every frame: a text that isn't a key is reported once and the default key opens the editor.
    /// </summary>
    private static Chord OpenChord
    {
        get
        {
            var text = OpenKey?.Value;
            var c = Chord.Parse(text, quiet: true);
            if (c.Valid || string.IsNullOrWhiteSpace(text)) return c;
            var fallback = (string)OpenKey.DefaultValue;
            if (_badOpenKey != text)
            {
                _badOpenKey = text;
                Plugin.L.LogWarning($"Editor key '{text}' is not a key: the editor opens with {fallback}.");
            }
            return Chord.Parse(fallback, quiet: true);
        }
    }

    /// <summary>Test harness: what a settings menu does, write the setting's text.</summary>
    public static void TestOpenKey(string text) => OpenKey.Value = text;

    public static void CheckOpenKey(Keyboard kb)
    {
        var c = OpenChord;
        if (c.PressedExactly(kb)) { Show(true); return; }
        // Near miss: the key without the right modifiers (or the desktop took the exact chord).
        try
        {
            if (c.Valid && c.Key.WasPressedThisFrame)
                Plugin.L.LogInfo($"Editor key {c.Key} pressed, but the editor opens with {c} " +
                                 $"(held: {(kb.ctrlKey.isPressed ? "Ctrl " : "")}{(kb.shiftKey.isPressed ? "Shift " : "")}{(kb.altKey.isPressed ? "Alt" : "")}).");
        }
        catch { /* unmapped key */ }
    }

    public static void OnKeys(Keyboard kb)
    {
        try
        {
            if (_capture != null) { HideHoverTip(); Capture(kb); return; }
            if (_confirmReset)
            {
                HideHoverTip();
                if (kb.escapeKey.wasPressedThisFrame) { _confirmReset = false; Refresh(); }
                return;
            }
            UpdateHoverTip();
            CheckRightClick();
            if (kb.escapeKey.wasPressedThisFrame || OpenChord.PressedExactly(kb))
            {
                // The game's input stays off until the closing keys are up: turned on in this frame, it took the
                // same Escape and opened its pause menu.
                _unblockOnRelease = true;
                Show(false);
            }
        }
        catch (Exception e) { Plugin.L.LogError(e); }
    }

    private static bool _unblockOnRelease;

    /// <summary>True while the editor, closed by a key, keeps the game's input off until every key is up.</summary>
    public static bool HoldingInput => _unblockOnRelease;

    /// <summary>Every frame: once the keys that closed the editor are up, the game's input comes back.</summary>
    public static void AfterClose(Keyboard kb)
    {
        if (!_unblockOnRelease || _visible || kb.anyKey.isPressed) return;
        _unblockOnRelease = false;
        BlockGameInput(false);
        Plugin.Dbg("Editor closed: game input back (keys released).");
    }

    /// <summary>Test host: close and destroy the editor's UI (the next copy of the mod builds its own).</summary>
    internal static void Unload()
    {
        if (_visible) Show(false);
        if (_root != null && !_root.WasCollected) Object.Destroy(_root);
        _root = null;
        _hoverBox = null;
        _hoverText = null;
        _hoverShown = null;
        _hoverTips.Clear();
        _sprites = null;
        _atlases = null;
        _font = null;
        _headerFont = null;
        _fontLang = null;
    }

    private static void Show(bool on)
    {
        try
        {
            _visible = on;
            if (on)
            {
                if (_root == null || _root.WasCollected) Build();
                _root.SetActive(true);
                _unblockOnRelease = false;
                ModifierGuard.Release(); // the editor's key has Ctrl: what the guard holds off must be on to be blocked and given back
                BlockGameInput(true);
                Bindings.ForgetAnywhere();
                GameKeys.Forget();
                _gameKeyText.Clear();
                if (_sprites != null) foreach (var k in _sprites.Where(kv => kv.Value == null).Select(kv => kv.Key).ToList()) _sprites.Remove(k);
                _atlases = null;
                // The first time in this game instance: the Global tab, and the selected unit for the Units tab.
                // After that, it reopens where it was (tab, unit, slot, open sections, scroll positions).
                if (!_openedBefore)
                {
                    _openedBefore = true;
                    _tab = "global";
                    try
                    {
                        var main = GameState.Selection != null && !GameState.Selection.WasCollected ? GameState.Selection.MainSelection : -1;
                        var id = GameState.EntityIdentifier(main);
                        if (id != null && UnitCatalog.Get(id) != null) { _unit = id; _slot = null; _openFactions.Add(UnitCatalog.Get(id).Faction); _faction = UnitCatalog.Get(id).Faction; }
                    }
                    catch { /* not in battle */ }
                }
                RankedGuard.Sync();
                Refresh();
                Plugin.Dbg("Editor opened.");
            }
            else
            {
                _capture = null;
                _confirmReset = false;
                HideHoverTip();
                SaveScroll();
                if (_root != null && !_root.WasCollected) _root.SetActive(false);
                if (!_unblockOnRelease) BlockGameInput(false);
                Plugin.Dbg("Editor closed.");
            }
        }
        catch (Exception e)
        {
            Plugin.L.LogError($"Editor: {e}");
            _visible = false;
            _capture = null;
            _confirmReset = false;
            if (_root != null && !_root.WasCollected) _root.SetActive(false);
            BlockGameInput(false);
        }
    }

    // ---------- test hooks (the test harness only; no mouse there) ----------

    internal static void TestShow(string unit, string slot, string tab, string faction)
    {
        if (!_visible) Show(true);
        _tab = tab ?? (unit != null || slot != null ? "units" : "global");
        if (unit != null) { var u = UnitCatalog.Get(unit); _unit = u?.Id ?? UnitCatalog.ProfileOf(unit); if (u != null) { _openFactions.Add(u.Faction); _faction = u.Faction; } }
        if (faction != null) { _openFactions.Add(faction); _faction = faction; }
        _slot = slot;
        Refresh();
    }

    private static string TestGrid()
    {
        var u = UnitCatalog.Get(_unit);
        if (u == null || u.IsBuilding) return "";
        var keys = PlannedAbilityKeys(u, Engine.Profile.PlanFor(u.Id, _plan).Where(x => !UnitCatalog.IsResearch(x)).ToList(), Engine.Profile);
        return string.Join(", ", WargearMenuGrid(u).Select((g, i) => $"'{g.up.Name}'@{g.col},{g.row} {ActionKey(Engine.Profile, $"InGameCommandsWargear/Wargear_Slot_{i}").text}")) +
               $"; slots shown {VisibleSlots(u).Count} of {u.SlotOptions.Count}; planned keys {string.Join(" ", keys.Select(k => k.text == "" ? "-" : k.text))}" +
               $"; plan [{string.Join(" ", Engine.Profile.PlanFor(u.Id, _plan))}]";
    }

    internal static void TestClose() { if (_visible) Show(false); }

    /// <summary>Test-only: close and open again, as the editor key does twice.</summary>
    internal static void TestReopen() { if (_visible) Show(false); Show(true); }

    /// <summary>Test-only: open the key capture popup (a key nothing uses), or cancel it.</summary>
    internal static void TestCapture(bool start)
    {
        if (start)
        {
            _testCaptured = null;
            StartCapture("Test key capture (changes nothing)", false, (c, _) => _testCaptured = c.ToLabel());
        }
        else CancelCapture();
    }

    /// <summary>Test-only: the screen centre of the n-th clickable key box of the panel shown (null: none).</summary>
    internal static Vector2? TestKeyBox(int n)
    {
        if (n < 0 || n >= _keyBoxRects.Count) return null;
        var r = _keyBoxRects[n];
        if (r == null || r.WasCollected) return null;
        var c = r.TransformPoint(r.rect.center);
        return new Vector2(c.x, c.y);
    }

    /// <summary>Test-only: the screen centre of the capture popup's Clear or Cancel button (null: not shown).</summary>
    internal static Vector2? TestCaptureButton(string which)
    {
        var r = which == "cancel" ? _captureCancel : which == "revert" ? _captureRevertButton : _captureClear;
        if (_capture == null || r == null || r.WasCollected) return null;
        var c = r.TransformPoint(r.rect.center); // a screen-space overlay canvas: world positions are screen pixels
        return new Vector2(c.x, c.y);
    }

    /// <summary>The clicks of the slots shown ("Option|opt:upg_x", "Planned|plan:0"), for tests.</summary>
    private static readonly Dictionary<string, Action> _clicks = new();

    /// <summary>Right clicks of shown slots: the slot's rect and what a right click on it does (take a planned
    /// upgrade out of the plan). Keyed like _clicks with "right|" in front, for tests.</summary>
    private static readonly List<(RectTransform rect, Action click)> _rightClicks = new();

    private static void RightClick(RectTransform rect, string id, Action click)
    {
        _rightClicks.Add((rect, click));
        _clicks["right|" + id] = click;
    }

    /// <summary>A right click this frame over a slot that has one: run it.</summary>
    private static readonly List<(RectTransform rect, RectTransform clip, string tip)> _hoverTips = new();
    private static RectTransform _hoverBox;
    private static TextMeshProUGUI _hoverText;
    private static string _hoverShown;

    private static void HoverTip(RectTransform rt, string tip)
    {
        if (rt == null || string.IsNullOrEmpty(tip)) return;
        RectTransform clip = null;
        var p = rt.parent;
        for (var i = 0; i < 4 && p != null; i++, p = p.parent)
            if (p.name == "Viewport") { clip = p.GetComponent<RectTransform>(); break; }
        _hoverTips.Add((rt, clip, tip));
    }

    private static void HideHoverTip()
    {
        _hoverShown = null;
        if (_hoverText != null && !_hoverText.WasCollected) _hoverText.text = "";
        if (_hoverBox != null && !_hoverBox.WasCollected && _hoverBox.gameObject.activeSelf)
            _hoverBox.gameObject.SetActive(false);
    }

    private static void EnsureHoverBox()
    {
        if (_hoverBox != null && !_hoverBox.WasCollected) return;
        if (_root == null || _root.WasCollected) return;
        _hoverBox = Box(_root.transform, "HoverTooltip", new Color(0.05f, 0.05f, 0.06f, 0.96f));
        _hoverBox.GetComponent<Image>().raycastTarget = false;
        Frame(_hoverBox, "Generic_Frame_ChamferedEdge_5px", 1.5f, Gold);
        _hoverBox.anchorMin = new Vector2(0.5f, 0.5f);
        _hoverBox.anchorMax = new Vector2(0.5f, 0.5f);
        _hoverBox.pivot = new Vector2(0f, 1f);
        _hoverText = Label(_hoverBox, "", 13.5f, Text, TextAlignmentOptions.TopLeft);
        _hoverText.raycastTarget = false;
        _hoverText.enableWordWrapping = true;
        Place(_hoverText.rectTransform, Vector2.zero, Vector2.one, new Vector2(12, 8), new Vector2(-12, -8));
        _hoverBox.gameObject.SetActive(false);
    }

    private static void UpdateHoverTip()
    {
        var m = Mouse.current;
        if (m == null || _hoverTips.Count == 0 || _root == null || _root.WasCollected) { HideHoverTip(); return; }
        var pos = m.position.ReadValue();
        string found = null;
        for (var i = _hoverTips.Count - 1; i >= 0; i--)
        {
            var (rect, clip, tip) = _hoverTips[i];
            if (rect == null || rect.WasCollected || !rect.gameObject.activeInHierarchy) continue;
            if (clip != null && (clip.WasCollected || !RectTransformUtility.RectangleContainsScreenPoint(clip, pos, null))) continue;
            if (RectTransformUtility.RectangleContainsScreenPoint(rect, pos, null)) { found = tip; break; }
        }
        if (found == null) { HideHoverTip(); return; }
        EnsureHoverBox();
        if (_hoverBox == null || _hoverBox.WasCollected) return;
        if (_hoverShown != found)
        {
            _hoverShown = found;
            var localized = I18n.T(found);
            if (_font != null && _hoverText.font != _font) _hoverText.font = _font;
            _hoverText.text = localized;
            var pref = _hoverText.GetPreferredValues(localized, 360f, 0f);
            var w = Mathf.Clamp(pref.x + 26f, 140f, 386f);
            var h = Mathf.Max(34f, pref.y + 18f);
            _hoverBox.sizeDelta = new Vector2(w, h);
        }
        var rootRt = _root.GetComponent<RectTransform>();
        if (RectTransformUtility.ScreenPointToLocalPointInRectangle(rootRt, pos, null, out var lp))
        {
            var size = _hoverBox.sizeDelta;
            var bounds = rootRt.rect;
            var x = lp.x + 16f;
            var y = lp.y - 18f;
            if (x + size.x > bounds.xMax - 12f) x = lp.x - size.x - 12f;
            if (x < bounds.xMin + 12f) x = bounds.xMin + 12f;
            if (y - size.y < bounds.yMin + 12f) y = lp.y + size.y + 12f;
            if (y > bounds.yMax - 12f) y = bounds.yMax - 12f;
            _hoverBox.anchoredPosition = new Vector2(x, y);
        }
        if (!_hoverBox.gameObject.activeSelf) _hoverBox.gameObject.SetActive(true);
        _hoverBox.SetAsLastSibling();
    }

    private static void CheckRightClick()
    {
        var m = Mouse.current;
        if (m == null || !m.rightButton.wasPressedThisFrame || _capture != null) return;
        var pos = m.position.ReadValue();
        foreach (var (rect, click) in _rightClicks.ToList())
            if (rect != null && !rect.WasCollected && rect.gameObject.activeInHierarchy &&
                RectTransformUtility.RectangleContainsScreenPoint(rect, pos, null)) { click(); return; }
    }

    /// <summary>Test-only: click a shown slot as the mouse does. False when no such slot is shown.</summary>
    internal static bool TestClick(string id)
    {
        if (!_clicks.TryGetValue(id, out var click)) return false;
        click();
        return true;
    }

    /// <summary>Test-only: change a profile setting through the editor's own save path (as a click does).</summary>
    internal static void TestEdit(string field, string value) =>
        Edit(pp => typeof(Profile).GetProperty(field)?.SetValue(pp, value));

    /// <summary>Test-only: every text currently drawn in the editor (for the UI language checks).</summary>
    internal static string TestText()
    {
        if (_root == null || _root.WasCollected) return "";
        var all = _root.GetComponentsInChildren<TextMeshProUGUI>(true);
        return all == null ? "" : string.Join(" / ", all.Where(t => t != null && (t != _hoverText || (_hoverBox != null && _hoverBox.gameObject.activeSelf))).Select(t => t.text ?? "").Where(s => s.Length > 0));
    }

    internal static string TestState() =>
        $"visible {_visible}, capture {(_capture != null ? _captureLabel : "none")}, captured {(_testCaptured ?? "none")}, tab {_tab}, unit {_unit} ({UnitCatalog.Get(_unit)?.Name}, role {UnitCatalog.Get(_unit)?.Role}), slot {_slot}, loca {(Loca.Ready ? "ready" : "not ready")}, card: " +
        string.Join(" | ", CardOfUnit().Select(e => $"{e.Slot} {e.OrderId} '{e.Name}' icon {e.Icon}/{e.Icon2}{(e.FromUpgrade ? " (upgrade)" : "")}")) +
        $" | upgrades: {string.Join(", ", UnitCatalog.Get(_unit)?.Upgrades.Select(u => $"{u.Id} max {u.Max} '{u.Name}'") ?? Array.Empty<string>())}" +
        $" | wargear grid: {TestGrid()}" +
        $" | panel: {PanelRowsText()}" +
        $" | options: {(UnitCatalog.Get(_unit) is { } ou ? string.Join(", ", WargearOptions(ou).Select(o => $"{o.up.Id}{(o.pre ? "(pre)" : "")} '{o.up.Name}'")) : "")}" +
        $" | no slot: {string.Join(", ", _noSlot.DefaultIfEmpty("none"))}" +
        $" | tooltips: {string.Join(" || ", _shownTips)}" +
        $" | list marks: {string.Join(", ", UnitCatalog.All().Where(x => x.Faction == "Necron").Select(x => (x, n: ConflictCount(x, Engine.Profile))).Where(t => t.n > 0).Select(t => $"{t.x.Id}!{t.n}"))}" +
        $" | list names: {string.Join(", ", UnitCatalog.All().Where(x => x.Faction.Contains("Marine") || string.IsNullOrWhiteSpace(x.Name) || x.Name == x.Id).Select(x => $"{x.Id}='{x.Name}'"))}" +
        $" | production: {string.Join(", ", UnitCatalog.Get(_unit)?.Production.Select(u => u.Ids != null ? $"{u.Name}[{string.Join("/", u.Ids)}]" : u.Id) ?? Array.Empty<string>())}" +
        $" | build menu: {string.Join(", ", UnitCatalog.Get(_unit)?.BuildMenu.Select(u => u.Id) ?? Array.Empty<string>())}" +
        $" | build cells: {string.Join(", ", _testBuildCells)}" +
        $" | conflicts: {string.Join(" / ", _cardConflicts.Select(c => Plain(c.text)).DefaultIfEmpty("none"))}" +
        $" | global conflicts: {string.Join(" / ", _globalConflicts.Select(c => c.Line).DefaultIfEmpty("none"))}" +
        $" | build menus: {string.Join(", ", UnitCatalog.All().Select(u => u.Faction).Distinct().Select(f => $"{f}={UnitCatalog.FactionBuildMenu(f).Count}"))}" +
        $" | duplicate names: {string.Join(", ", UnitCatalog.All().GroupBy(u => (u.Faction, u.IsBuilding, u.Name)).Where(g => g.Count() > 1).Select(g => $"{g.Key.Name} ({string.Join(" ", g.Select(u => u.Id))})").DefaultIfEmpty("none"))}";

    private static string Plain(string rich) => System.Text.RegularExpressions.Regex.Replace(rich ?? "", "<[^>]+>", "");

    private static void BlockGameInput(bool block)
    {
        if (block)
        {
            var actions = InputSystem.ListEnabledActions();
            var maps = new HashSet<IntPtr>();
            foreach (var existing in _disabledMaps)
                if (existing != null && !existing.WasCollected) maps.Add(existing.Pointer);
            for (var i = 0; i < actions.Count; i++)
            {
                var m = actions[i]?.actionMap;
                if (m == null || m.WasCollected || string.Equals(m.name, "UI", StringComparison.OrdinalIgnoreCase) || !maps.Add(m.Pointer)) continue;
                _disabledMaps.Add(m);
            }
            foreach (var m in _disabledMaps)
                if (m != null && !m.WasCollected) try { m.Disable(); } catch { }
        }
        else
        {
            var inBattle = KingArt.BattleLib.Battle.Instance != null;
            foreach (var m in _disabledMaps)
            {
                if (m == null || m.WasCollected) continue;
                if (!inBattle && (m.name.StartsWith("InGame", StringComparison.OrdinalIgnoreCase) || string.Equals(m.name, "Gameplay", StringComparison.OrdinalIgnoreCase)))
                    continue;
                try { m.Enable(); } catch { }
            }
            _disabledMaps.Clear();
            Engine.ReapplyShadowing();
        }
    }

    // ---------- key capture ----------

    // Combination capture (a modifier setting that takes several modifiers, e.g. Ctrl+Shift): the modifiers held
    // together are gathered and the capture ends when they are all released.
    private static bool _captureCombo;
    private static (bool ctrl, bool shift, bool alt) _comboHeld;
    private static string _comboText;

    private static void StartCapture(string label, bool modifierOnly, Action<Chord, bool> done, bool combo = false, Action revert = null)
    {
        // The key or click that just closed a capture doesn't open another (a UI Submit on the key box).
        if (Time.frameCount == _captureClosedFrame) return;
        _captureCombo = combo && modifierOnly; _comboHeld = default; _comboText = null; _captureRevert = revert;
        _capture = done; _captureModifier = modifierOnly; _captureLabel = label;
        _captureStartedFrame = Time.frameCount;
        Refresh();
    }

    /// <summary>The key capture: a popup over the dimmed editor, with Clear and Cancel (Backspace / Esc work too).</summary>
    private static void CapturePopup()
    {
        var dim = Box(_body, "CaptureDim", new Color(0f, 0f, 0f, 0.75f));
        Place(dim, Vector2.zero, Vector2.one, new Vector2(-16, -16), new Vector2(16, 96));
        dim.GetComponent<Image>().raycastTarget = true; // clicks don't reach the page under it
        var pop = MenuBg(dim, "CapturePopup", Panel);
        Place(pop, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-285, -135), new Vector2(285, 135));
        Frame(pop, "MAINMENU_DROPDOWN_BOX_atlas", 4.5f, new Color(0.88f, 0.82f, 0.72f, 0.85f));
        var strip = HudSprite("HUD_TOOLTIP_INNER_FRAME_HEADER");
        if (strip != null)
        {
            var sh = Box(pop, "TitleStrip", new Color(0.85f, 0.85f, 0.85f, 0.95f), strip);
            var si = sh.GetComponent<Image>(); si.raycastTarget = false; si.preserveAspect = false; si.type = Image.Type.Sliced; si.pixelsPerUnitMultiplier = 2f;
            Place(sh, new Vector2(0, 1), new Vector2(1, 1), new Vector2(14, -48), new Vector2(-14, -14));
        }
        var hd = Label(pop, "REBIND KEY", 16, Gold, TextAlignmentOptions.Left, font: _headerFont);
        hd.characterSpacing = 3;
        Place(hd.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(26, -46), new Vector2(-120, -16));
        var ls = Label(pop, "Listening…", 13, Dim, TextAlignmentOptions.Right);
        Place(ls.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(26, -46), new Vector2(-26, -16));
        var title = Label(pop, _captureLabel, 19, GoldLight, TextAlignmentOptions.Left, font: _headerFont);
        title.enableWordWrapping = false; Clip(title);
        Place(title.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(22, -88), new Vector2(-22, -56));
        var well = Box(pop, "Well", Well);
        Frame(well, "Generic_Frame_ChamferedEdge_5px", 1.5f, LineHi);
        Place(well, new Vector2(0, 0), new Vector2(1, 1), new Vector2(22, 72), new Vector2(-22, -96));
        var hint = Label(well, $"Press the {(_captureModifier ? "modifier, key or side mouse button (Mouse 4 / 5)" : "key, side mouse button (Mouse 4 / 5) or chord (with Ctrl / Shift / Alt)")} now.",
            15, Text, TextAlignmentOptions.Center);
        Place(hint.rectTransform, Vector2.zero, Vector2.one, new Vector2(14, 6), new Vector2(-14, -6));
        var deco = HudSprite("MAINMENU_BUTTON_FRAME_DECO_DIVIDER");
        if (deco != null)
        {
            var dv = Box(pop, "Deco", new Color(1, 1, 1, 0.7f), deco);
            dv.GetComponent<Image>().raycastTarget = false;
            Place(dv, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(-8, 56), new Vector2(8, 70));
        }
        var row = Row(pop, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-350, 16), new Vector2(-22, 52));
        _captureClear = Button(row, "Clear  <size=12><color=#9C968B>(Backspace)</color></size>", ClearCapture, 160, 36, Panel2).GetComponent<RectTransform>();
        _captureCancel = Button(row, "Cancel  <size=12><color=#C9A24B>(Esc)</color></size>", CancelCapture, 160, 36, Panel2, active: true).GetComponent<RectTransform>();
        _captureRevertButton = null;
        if (_captureRevert != null)
        {
            // A game key you changed: give the game's own key back (Clear leaves it with no key).
            var left = Row(pop, Vector2.zero, Vector2.zero, new Vector2(22, 16), new Vector2(212, 52));
            _captureRevertButton = Button(left, "Revert to game key", RevertCapture, 190, 36, Panel2).GetComponent<RectTransform>();
        }
    }

    // The popup's buttons, handled on the left click itself (Capture runs before the UI's click event).
    private static RectTransform _captureClear, _captureCancel, _captureRevertButton;
    private static Action _captureRevert;
    private static bool _confirmReset;

    /// <summary>Confirmation dialog for Reset (same frame/well/divider UI as CapturePopup): Yes resets every
    /// setting (profile + editor key + debug log) to default, No / Esc cancels.</summary>
    private static void ConfirmResetPopup()
    {
        var dim = Box(_body, "ConfirmDim", new Color(0f, 0f, 0f, 0.75f));
        Place(dim, Vector2.zero, Vector2.one, new Vector2(-16, -16), new Vector2(16, 96));
        dim.GetComponent<Image>().raycastTarget = true;
        var pop = MenuBg(dim, "ConfirmResetPopup", Panel);
        Place(pop, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-270, -115), new Vector2(270, 115));
        Frame(pop, "MAINMENU_DROPDOWN_BOX_atlas", 4.5f, new Color(0.88f, 0.82f, 0.72f, 0.85f));
        var strip = HudSprite("HUD_TOOLTIP_INNER_FRAME_HEADER");
        if (strip != null)
        {
            var sh = Box(pop, "TitleStrip", new Color(0.85f, 0.85f, 0.85f, 0.95f), strip);
            var si = sh.GetComponent<Image>(); si.raycastTarget = false; si.preserveAspect = false; si.type = Image.Type.Sliced; si.pixelsPerUnitMultiplier = 2f;
            Place(sh, new Vector2(0, 1), new Vector2(1, 1), new Vector2(14, -48), new Vector2(-14, -14));
        }
        var hd = Label(pop, "RESET SETTINGS", 16, Gold, TextAlignmentOptions.Left, font: _headerFont);
        hd.characterSpacing = 3;
        Place(hd.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(26, -46), new Vector2(-26, -16));
        var well = Box(pop, "Well", Well);
        Frame(well, "Generic_Frame_ChamferedEdge_5px", 1.5f, LineHi);
        Place(well, new Vector2(0, 0), new Vector2(1, 1), new Vector2(22, 72), new Vector2(-22, -62));
        var msg = Label(well, "Resets all settings to default. Are you sure ?", 15.5f, Text, TextAlignmentOptions.Center);
        Place(msg.rectTransform, Vector2.zero, Vector2.one, new Vector2(14, 6), new Vector2(-14, -6));
        var deco = HudSprite("MAINMENU_BUTTON_FRAME_DECO_DIVIDER");
        if (deco != null)
        {
            var dv = Box(pop, "Deco", new Color(1, 1, 1, 0.7f), deco);
            dv.GetComponent<Image>().raycastTarget = false;
            Place(dv, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(-8, 56), new Vector2(8, 70));
        }
        Action yes = DoResetAll;
        Action no = () => { _confirmReset = false; Refresh(); };
        _clicks["button|ConfirmResetYes"] = yes;
        _clicks["button|ConfirmResetNo"] = no;
        var row = Row(pop, new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(-164, 16), new Vector2(164, 52));
        Button(row, "Yes", yes, 156, 36, Panel2);
        Button(row, "No", no, 156, 36, Panel2, active: true);
    }

    private static void DoResetAll()
    {
        _confirmReset = false;
        RankedGuard.ResetMultiplayerOverride(); // Fair on by default in multiplayer again
        var fresh = new Profile();
        if (Engine.Profile?.GameKeys != null)
            fresh.GameKeys = new Dictionary<string, string>(Engine.Profile.GameKeys);
        if (OpenKey != null) OpenKey.Value = (string)OpenKey.DefaultValue;
        if (Plugin.DebugLog != null) Plugin.DebugLog.Value = (bool)Plugin.DebugLog.DefaultValue;
        Engine.SaveAndApply(fresh);
        HudBadges.RestoreAll();
        GameActions.EnsureApplied();
        Bindings.ForgetAnywhere();
        GameKeys.Forget();
        var k = GameKeys.All();
        if (GameKeys.Complete(k)) GameKeys.TakeSnapshot(k);
        Plugin.L.LogInfo("Editor: all settings reset to default.");
        Refresh();
    }

    private static void RevertCapture()
    {
        var r = _captureRevert; _capture = null; _captureRevert = null; _captureClosedFrame = Time.frameCount;
        try { r?.Invoke(); }
        catch (Exception e) { Plugin.L.LogError($"Editor capture: {e}"); }
        Refresh();
    }

    private static bool PointerOn(RectTransform r)
    {
        var m = Mouse.current;
        return r != null && m != null && RectTransformUtility.RectangleContainsScreenPoint(r, m.position.ReadValue(), null);
    }

    private static readonly Key[] AllKeys = ((Key[])Enum.GetValues(typeof(Key)))
        .Where(k => k != Key.None && k != Key.IMESelected).ToArray();
    private static bool _refreshedInCapture;

    private static void CancelCapture() { _capture = null; _captureClosedFrame = Time.frameCount; Refresh(); }

    private static void ClearCapture()
    {
        var c0 = _capture; _capture = null; _captureClosedFrame = Time.frameCount;
        _refreshedInCapture = false;
        try { c0?.Invoke(default, _captureModifier); }
        catch (Exception e) { Plugin.L.LogError($"Editor capture: {e}"); }
        finally { if (!_refreshedInCapture) Refresh(); }
    }

    private static void Capture(Keyboard kb)
    {
        if (kb.escapeKey.wasPressedThisFrame) { CancelCapture(); return; }
        if (kb.backspaceKey.wasPressedThisFrame || kb.deleteKey.wasPressedThisFrame) { ClearCapture(); return; }
        if (InputKey.WasMousePressedThisFrame(MouseKey.Left))
        {
            if (PointerOn(_captureClear)) { ClearCapture(); return; }
            if (PointerOn(_captureCancel)) { CancelCapture(); return; }
            if (_captureRevert != null && PointerOn(_captureRevertButton)) { RevertCapture(); return; }
        }
        // A left click that opened the capture popup is still the same frame's press; wait one frame so it is
        // not captured as Mouse 1.
        if (Time.frameCount > _captureStartedFrame)
            foreach (var mouse in AllMouseKeys)
            {
                if (!InputKey.WasMousePressedThisFrame(mouse)) continue;
                var chord = _captureModifier ? new Chord(mouse)
                    : new Chord(mouse, kb.ctrlKey.isPressed, kb.shiftKey.isPressed, kb.altKey.isPressed);
                FinishCapture(chord);
                return;
            }
        if (_captureCombo)
        {
            bool c = kb.ctrlKey.isPressed, sh = kb.shiftKey.isPressed, a = kb.altKey.isPressed;
            _comboHeld = (_comboHeld.ctrl || c, _comboHeld.shift || sh, _comboHeld.alt || a);
            if ((_comboHeld.ctrl || _comboHeld.shift || _comboHeld.alt) && !c && !sh && !a)
            {
                var parts = new List<string>();
                if (_comboHeld.ctrl) parts.Add("Ctrl");
                if (_comboHeld.shift) parts.Add("Shift");
                if (_comboHeld.alt) parts.Add("Alt");
                _comboText = string.Join("+", parts);
                FinishCapture(new Chord(Key.LeftCtrl));
                return;
            }
        }
        foreach (var key in AllKeys)
        {
            UnityEngine.InputSystem.Controls.KeyControl ctl;
            try { ctl = kb[key]; } catch { continue; }
            if (ctl == null || !ctl.wasPressedThisFrame) continue;
            if (Chord.IsModifier(key) && (!_captureModifier || _captureCombo)) continue; // wait for the real key / the release
            var chord = _captureModifier ? new Chord(key)
                : new Chord(key, kb.ctrlKey.isPressed, kb.shiftKey.isPressed, kb.altKey.isPressed);
            FinishCapture(chord);
            return;
        }
    }

    private static void FinishCapture(Chord chord)
    {
        var c = _capture; _capture = null; _captureClosedFrame = Time.frameCount;
        _refreshedInCapture = false;
        try { c?.Invoke(chord, _captureModifier); }
        catch (Exception e) { Plugin.L.LogError($"Editor capture: {e}"); }
        finally { if (!_refreshedInCapture) Refresh(); }
    }

    private static string ModifierText(Chord c)
    {
        if (!c.Valid) return "";
        if (c.Key.IsMouse) return KeyNames.ProfileName(c.Key);
        return c.Key.KeyboardKey switch
        {
            Key.LeftCtrl or Key.RightCtrl => "Ctrl",
            Key.LeftShift or Key.RightShift => "Shift",
            Key.LeftAlt or Key.RightAlt => "Alt",
            _ => c.Key.KeyboardKey.ToString(),
        };
    }

    // ---------- profile editing ----------

    private static void Edit(Action<Profile> change)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var p = Engine.Profile.Clone();
        change(p);
        Prune(p);
        Engine.SaveAndApply(p);
        // Now, not when the editor closes: the window reads the live actions, which would still have the old keys.
        GameActions.EnsureApplied();
        Bindings.ForgetAnywhere();
        var applied = sw.ElapsedMilliseconds;
        _refreshedInCapture = true;
        Refresh();
        Plugin.Dbg($"Editor: change saved and applied in {applied} ms, window redrawn in {sw.ElapsedMilliseconds - applied} ms.");
    }

    private static AbilitySettings Settings(Profile p, string orderId, bool create)
    {
        var key = UnitCatalog.PlanKey(_unit);
        if (!p.Units.TryGetValue(key, out var u)) { if (!create) return null; p.Units[key] = u = new(); }
        if (!u.TryGetValue(orderId, out var s)) { if (!create) return null; u[orderId] = s = new(); }
        return s;
    }

    private static string MulticastName(SeveralUnitsMode m) => m switch
    {
        SeveralUnitsMode.All => "All units",
        SeveralUnitsMode.Closest => "Closest unit (to the target)",
        SeveralUnitsMode.Single => "One unit per press (in turn)",
        _ => "Game default",
    };

    private static bool Empty(AbilitySettings s) => s.Key == null && s.AutoCastByDefault == null && s.QuickCast == null && s.SeveralUnits == null && s.Shared == null;

    private static void Prune(Profile p)
    {
        foreach (var k in p.Abilities.Where(kv => kv.Value == null || Empty(kv.Value)).Select(kv => kv.Key).ToList()) p.Abilities.Remove(k);
        foreach (var (unit, dict) in p.Units.ToList())
        {
            foreach (var k in dict.Where(kv => kv.Value == null || Empty(kv.Value)).Select(kv => kv.Key).ToList()) dict.Remove(k);
            if (dict.Count == 0) p.Units.Remove(unit);
        }
        for (var n = 1; n <= 3; n++)
            foreach (var k in p.Plans(n).Where(kv => kv.Value == null || kv.Value.Count == 0).Select(kv => kv.Key).ToList()) p.Plans(n).Remove(k);
    }

    // ---------- window ----------

    private static string _fontLang;

    /// <summary>Pick the editor's body and header fonts for the game's active text language.
    /// Korean uses a separate Hangul font asset that the game's LocalizationFontReplaceBinding assigns.</summary>
    private static void RefreshFonts()
    {
        var lang = I18n.ActiveLanguage;
        if (_font != null && !_font.WasCollected && _fontLang == lang) return;
        _fontLang = lang;
        var fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
        TMP_FontAsset picked = null;
        if (I18n.Korean)
        {
            try
            {
                foreach (var b in Object.FindObjectsOfType<KingArt.Ui.Public.MVVM.LocalizationFontReplaceBinding>())
                {
                    var f = b?.Label?.font;
                    if (f != null && !f.WasCollected && f.name.Contains("KR", StringComparison.OrdinalIgnoreCase)) { picked = f; break; }
                }
            }
            catch { /* scene lookup optional */ }
            picked ??= fonts.FirstOrDefault(f => f != null && f.name == "NotoSansKR-Regular SDF_hangul_syllables")
                    ?? fonts.FirstOrDefault(f => f != null && f.name.Contains("NotoSansKR", StringComparison.OrdinalIgnoreCase) && !f.name.Contains("Bigger", StringComparison.OrdinalIgnoreCase))
                    ?? fonts.FirstOrDefault(f => f != null && f.name.Contains("NotoSansKR", StringComparison.OrdinalIgnoreCase));
        }
        _font = picked
                ?? fonts.FirstOrDefault(f => f != null && f.name == "Saira-Regular SDF")
                ?? fonts.FirstOrDefault(f => f != null && !f.name.Contains("Fallback", StringComparison.OrdinalIgnoreCase))
                ?? fonts.FirstOrDefault();
        _headerFont = fonts.FirstOrDefault(f => f != null && f.name == "Grenze-SemiBold SDF") ?? _font;
        Plugin.Dbg($"Editor: fonts for {lang}: body='{_font?.name}', header='{_headerFont?.name}'.");
    }

    private static void Build()
    {
        RefreshFonts();
        _root = new GameObject("BetterHotkeysEditor");
        Object.DontDestroyOnLoad(_root);
        var canvas = _root.AddComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32000;
        var scaler = _root.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920, 1080);
        scaler.matchWidthOrHeight = 0.5f;
        _root.AddComponent<GraphicRaycaster>();

        var scrim = Box(_root.transform, "Scrim", new Color(0f, 0f, 0f, 0.72f));
        Place(scrim, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

        // The game's own tiled menu background texture framed by its outer iron border.
        var win = MenuBg(_root.transform, "Window", Bg);
        // The whole screen, less a margin; the scaler keeps the text size in step with the screen size.
        Place(win, Vector2.zero, Vector2.one, new Vector2(24, 24), new Vector2(-24, -24));
        var frameSprite = HudSprite("MAINMENU_CLICKABLE_BOX_atlas") ?? HudSprite("BUTTON_STANCES_FRAME");
        if (frameSprite != null)
        {
            var frame = Box(win, "Frame", Color.white, frameSprite);
            frame.GetComponent<Image>().raycastTarget = false;
            if (frameSprite.border != Vector4.zero) frame.GetComponent<Image>().fillCenter = false;
            Place(frame, Vector2.zero, Vector2.one, new Vector2(-4, -4), new Vector2(4, 4));
        }
        // The game's winged header plate carries the title; game-framed tabs sit beside it.
        var headerSprite = HudSprite("MAINMENU_CHOOSE_HEADER_BG");
        var header = Box(win, "Header", headerSprite != null ? Color.white : Panel, headerSprite);
        Place(header, new Vector2(0, 1), new Vector2(0, 1), new Vector2(14, -78), new Vector2(510, -4));
        var title = Label(header, "Better Hotkeys", 26, GoldLight, TextAlignmentOptions.Center, font: _headerFont);
        Place(title.rectTransform, Vector2.zero, Vector2.one, new Vector2(92, 6), new Vector2(-92, -6));
        _tabRow = Row(win, new Vector2(0, 1), new Vector2(1, 1), new Vector2(526, -64), new Vector2(-190, -22)).GetComponent<RectTransform>();
        var close = Button(win, "Close  <color=#9C968B>(Esc)</color>", () => Show(false), 152, 40);
        _closeLabel = close.GetComponentInChildren<TextMeshProUGUI>();
        Place(close.GetComponent<RectTransform>(), new Vector2(1, 1), new Vector2(1, 1), new Vector2(-172, -63), new Vector2(-20, -23));
        var body = new GameObject("Body", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        body.transform.SetParent(win, false);
        _body = body.GetComponent<RectTransform>();
        Place(_body, Vector2.zero, Vector2.one, new Vector2(16, 16), new Vector2(-16, -92));
    }

    private static RectTransform _tabRow;
    private static TextMeshProUGUI _closeLabel;
    /// <summary>The faction whose units the Units tab lists (one tab per faction).</summary>
    private static string _faction;

    /// <summary>Text with CJK (or other wide East Asian) characters.</summary>
    private static bool HasCjk(string s) => !string.IsNullOrEmpty(s) && s.Any(c => c >= '⺀' && c <= '￯');

    /// <summary>Cut a one-line label with "…" when too long. Not CJK text: glyphs the game's CJK fallback font adds
    /// on first use measure wrong in that frame, and the label came out as "…" alone.</summary>
    private static void Clip(TextMeshProUGUI l) => l.overflowMode = HasCjk(l.text) ? TextOverflowModes.Overflow : TextOverflowModes.Ellipsis;

    /// <summary>A faction's name as the game writes it (faction_&lt;id&gt;_name), in the game's language.</summary>
    private static string FactionTitle(string f) => Loca.First(FactionFallback(f), $"faction_{(f ?? "").ToLowerInvariant()}_name");

    private static string FactionFallback(string f) => f switch
    {
        "Necron" => "Necrons", "Ork" => "Orks", "SpaceMarine" => "Space Marines", _ => Pretty(f),
    };

    /// <summary>The window's tabs: Global, then one per faction; the open one in antique brass with a bottom rule.</summary>
    private static void BuildTabs()
    {
        if (_tabRow == null || _tabRow.WasCollected) return;
        for (var i = _tabRow.childCount - 1; i >= 0; i--) Object.Destroy(_tabRow.GetChild(i).gameObject);
        _tabRow.GetComponent<HorizontalLayoutGroup>().spacing = 6;
        var tabW = 148f;
        TabStyle(Button(_tabRow, "GLOBAL", () => { _tab = "global"; Refresh(); }, 122, 40, Panel2, active: _tab == "global", header: true), _tab == "global");
        foreach (var f in UnitCatalog.All().Select(u => u.Faction).Where(f => !string.IsNullOrEmpty(f)).Distinct())
        {
            var fac = f;
            var open = _tab != "global" && fac == _faction;
            var title = FactionTitle(fac).ToUpperInvariant();
            TabStyle(Button(_tabRow, title, () =>
            {
                _tab = "units"; _faction = fac;
                if (UnitCatalog.Get(_unit)?.Faction != fac && !(_unit ?? "").EndsWith(fac)) { _unit = null; _slot = null; }
                Refresh();
            }, Math.Max(tabW, 38 + 10.5f * title.Length), 40, Panel2, active: open, header: true), open);
        }
    }

    private static void TabStyle(Button b, bool active)
    {
        var l = b.GetComponentInChildren<TextMeshProUGUI>();
        if (l != null) { l.fontSize = 14.5f; l.enableWordWrapping = false; l.characterSpacing = 2; l.color = active ? GoldLight : Dim; }
    }

    private static void Refresh()
    {
        if (_body == null || _root == null || _root.WasCollected) return;
        RefreshFonts();
        if (_closeLabel != null && !_closeLabel.WasCollected)
        {
            if (_font != null) _closeLabel.font = _font;
            _closeLabel.text = I18n.T("Close  <color=#9C968B>(Esc)</color>");
        }
        BuildTabs();
        _shownTips.Clear();
        _clicks.Clear();
        _rightClicks.Clear();
        _hoverTips.Clear();
        HideHoverTip();
        SaveScroll();
        _scrollViews.Clear();
        _actionChords.Clear();
        _gameKeyText.Clear();
        for (var i = _body.childCount - 1; i >= 0; i--) Object.Destroy(_body.GetChild(i).gameObject);
        try
        {
            if (_tab == "global") BuildGlobal(); else BuildUnits();
            if (_capture != null) CapturePopup();
            else if (_confirmReset) ConfirmResetPopup();
        }
        catch (Exception e) { Plugin.L.LogError($"Editor refresh: {e}"); }
    }

    // ---------- Units tab ----------

    private class Entry
    {
        public string Slot, OrderId, Icon, Icon2, Name;
        public bool IsAbility, CanAutoCast, FromUpgrade, Unbought;
        /// <summary>A pre-installed upgrade without an ability (a hero's weapon): the HUD keeps its slot but shows no
        /// key, and the slot's key does nothing for this unit.</summary>
        public bool Passive => (FromUpgrade && !IsAbility && Command == null) || (Command == null && UnitCatalog.IsPassive(OrderId));
        /// <summary>A game command of the stance column ("InGameCommands/AttachHero"): its key is a GameActionKeys entry.</summary>
        public string Command;
    }

    private static readonly HashSet<string> _openFactions = new(StringComparer.OrdinalIgnoreCase);
    // Scroll positions of the window's lists, kept across redraws (each click redraws the window).
    private static readonly Dictionary<string, RectTransform> _scrollViews = new();
    private static readonly Dictionary<string, float> _scrollY = new();
    private static bool _openedBefore;

    /// <summary>Remember where every shown list is scrolled (restored when it is drawn again).</summary>
    private static void SaveScroll()
    {
        foreach (var (id, rt) in _scrollViews)
            try { if (rt != null && !rt.WasCollected && rt.gameObject != null) _scrollY[id] = rt.anchoredPosition.y; } catch { /* destroyed */ }
    }
    private static readonly Dictionary<string, string> _gameKeyText = new();

    /// <summary>The card of the shown unit, from the unit catalog (game data, or the exact card seen in battle).</summary>
    private static List<Entry> CardOfUnit() =>
        UnitCatalog.Get(_unit)?.Buttons.Select(b => new Entry
        {
            Slot = b.Slot, OrderId = b.OrderId, Icon = b.Icon, Icon2 = b.Icon2, Name = b.Name, IsAbility = b.IsAbility, CanAutoCast = b.CanAutoCast, FromUpgrade = b.FromUpgrade, Unbought = b.Unbought,
        }).OrderBy(e => e.Slot.StartsWith("Order_Slot") ? 0 : e.Slot.StartsWith("Wargear_Slot") ? 1 : 2)
          .ThenBy(e => SlotIndex(e.Slot)).ToList()
        ?? new List<Entry>();

    private static int SlotIndex(string slot) => slot != null && int.TryParse(slot.Substring(slot.LastIndexOf('_') + 1), out var n) ? n : 99;

    // The stance column and attach button of the HUD: game commands, the same for every unit.
    private static readonly (string name, string[] keywords, string[] icons)[] Commands =
    {
        ("Aggressive stance", new[] { "Aggressive" }, new[] { "Icon_Stance_Aggressive" }),
        ("Defensive stance", new[] { "Defensive" }, new[] { "Icon_Stance_Defensive" }),
        ("Hold position", new[] { "Stationary", "HoldPosition", "Hold" }, new[] { "Icon_Stance_Stationary" }),
        ("Melee / ranged", new[] { "CombatStyle", "MeleeRanged" }, new[] { "Icon_Order_Ranged" }),
        ("Attach to hero", new[] { "AttachHero" }, new[] { "Icon_Order_LinkHero" }),
    };

    /// <summary>The mod's own commands shown on the card (the stance keys): profile getter and setter.</summary>
    private static readonly Dictionary<string, (Func<Profile, string> get, Action<Profile, string> set)> ModCommands = new()
    {
        ["BetterHotkeys/StanceAggressive"] = (p => p.StanceAggressive, (p, v) => p.StanceAggressive = v),
        ["BetterHotkeys/StanceDefensive"] = (p => p.StanceDefensive, (p, v) => p.StanceDefensive = v),
        ["BetterHotkeys/StanceHold"] = (p => p.StanceHold, (p, v) => p.StanceHold = v),
    };
    private static readonly string[] StanceCommands = { "BetterHotkeys/StanceAggressive", "BetterHotkeys/StanceDefensive", "BetterHotkeys/StanceHold" };

    private static Entry CommandEntry(int i)
    {
        var (name, keywords, icons) = Commands[i];
        if (i < 3) return new Entry { Slot = "cmd:" + i, OrderId = StanceCommands[i], Name = name, Icon = icons[0], Command = StanceCommands[i] };
        var (path, _) = Bindings.CommandAnywhere(keywords);
        return new Entry { Slot = "cmd:" + i, OrderId = path ?? "(no game action)", Name = name, Icon = icons[0], Icon2 = icons.ElementAtOrDefault(1), Command = path ?? "" };
    }

    private static void BuildUnits()
    {
        var p = Engine.Profile;
        // Left: the open faction's units and buildings (one tab per faction), with the game's portraits.
        var units = UnitCatalog.All();
        var shown = UnitCatalog.Get(_unit);
        _faction ??= shown?.Faction ?? units.FirstOrDefault()?.Faction;
        if (shown != null && shown.Faction != _faction) shown = null;
        var left = Scroll(_body, new Vector2(0, 0), new Vector2(0, 1), new Vector2(0, 0), new Vector2(ListW, 0), "units:" + _faction);
        if (units.Count == 0) Label(left, "The game's unit data isn't loaded yet.", 16, Dim, TextAlignmentOptions.Left, 30);
        var faction = _faction;
        if (faction != null)
        {
            var group = units.Where(u => u.Faction == faction).ToList();
            ListHeading(left, "UNITS");
            var bmId = BuildMenuPrefix + faction;
            var bm = UnitCatalog.FactionBuildMenu(faction);
            BuildMenuRow(left, bm.Count > 0 ? UnitCatalog.Get(bm[0].Id)?.Portrait ?? bm[0].Icon : null, _unit == bmId, () => { _unit = bmId; _slot = null; Refresh(); });
            var buildingsHeader = false;
            foreach (var unit in group)
            {
                if (unit.IsBuilding && !buildingsHeader)
                {
                    buildingsHeader = true;
                    ListHeading(left, "BUILDINGS");
                }
                var u = unit.Id;
                UnitRow(left, unit, u == shown?.Id, () => { _unit = u; _slot = null; Refresh(); });
            }
        }
        _badKeys.Clear();
        _cardConflicts.Clear();
        if (_unit != null && _unit.StartsWith(BuildMenuPrefix)) { FactionBuildMenuPage(_unit.Substring(BuildMenuPrefix.Length), p); return; }
        if (shown == null)
        {
            var hint = Label(_body, "Pick a unit or a building in the list (or select one in game) to edit its card.", 20, Dim, TextAlignmentOptions.Center);
            Place(hint.rectTransform, Vector2.zero, Vector2.one, new Vector2(ListW + 16, 0), new Vector2(-InspW - 16, 0));
            return;
        }
        _unit = shown.Id;
        var entries = CardOfUnit();
        ComputeConflicts(shown, entries, p);

        // Centre, in one framed panel that scrolls: the unit, its card as the game lays it out, the plan, then the
        // panel of the button picked on the card (right under what it edits).
        var centreBox = PanelBox(_body, "Centre");
        Place(centreBox, new Vector2(0, 0), new Vector2(1, 1), new Vector2(ListW + 16, 0), new Vector2(-InspW - 16, 0));
        var centre = ScrollPane(centreBox, Vector2.zero, Vector2.one, new Vector2(16, 14), new Vector2(-4, -14), "centre:" + shown.Id);
        const float headH = 104;
        var uc = Box(centre, "UnitHead", Clear);
        Place(uc, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -headH), new Vector2(800 * S, 0));
        var pf = Box(uc, "PortraitFrame", new Color(0.05f, 0.05f, 0.06f, 1));
        Place(pf, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -92), new Vector2(92, 0));
        Frame(pf, "BUTTON_STANCES_FRAME", 1f);
        var art = Icon(shown.Portrait);
        if (art != null)
        {
            var ai = Box(pf, "Art", Color.white, art);
            ai.GetComponent<Image>().preserveAspect = true; ai.GetComponent<Image>().raycastTarget = false;
            Place(ai, Vector2.zero, Vector2.one, new Vector2(6, 6), new Vector2(-6, -6));
        }
        var t = Label(uc, shown.Name, 28, GoldLight, TextAlignmentOptions.Left, font: _headerFont);
        t.enableWordWrapping = false;
        Place(t.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(108, -42), new Vector2(0, 0));
        var bullets = string.IsNullOrEmpty(shown.Description) ? "" :
            System.Text.RegularExpressions.Regex.Replace(shown.Description, "</?indent[^>]*>", "");
        var info = Label(uc, $"<color=#E1BE64><size=16>{shown.Role ?? (shown.IsBuilding ? "Building" : FactionTitle(shown.Faction))}</size></color>\n{bullets}",
            13, new Color(0.9f, 0.89f, 0.85f, 1), TextAlignmentOptions.TopLeft);
        Place(info.rectTransform, new Vector2(0, 0), new Vector2(1, 1), new Vector2(108, 0), new Vector2(0, -46));

        // A building's card is its orders row; a unit's has the stances, the wargear row and the attached unit's row.
        var cardH = shown.IsBuilding ? 140f : 470f;
        var card = Box(centre, "HudCard", Clear);
        Place(card, new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, -headH - 6 - cardH * S), new Vector2(800 * S, -headH - 6));
        BuildCard(card, shown, entries, p);

        // Under the card: the wargear menu (units) or the production and research panels (buildings).
        var planGo = new GameObject("Plan", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        planGo.transform.SetParent(centre, false);
        var plan = planGo.GetComponent<RectTransform>();
        plan.anchorMin = new Vector2(0, 1); plan.anchorMax = new Vector2(0, 1); plan.pivot = new Vector2(0, 1);
        plan.anchoredPosition = new Vector2(0, -headH - 6 - cardH * S - 12);
        plan.sizeDelta = new Vector2(800 * S, 0);
        if (shown.IsBuilding) BuildingPanels(plan, shown, p);
        else WargearPanel(plan, shown, p, 800); // a builder's build menu has its own page (Build menu, top of the faction)
        float PlanBottom()
        {
            var b = 0f;
            foreach (var r in plan.GetComponentsInChildren<RectTransform>())
                if (r != plan) b = Math.Min(b, plan.InverseTransformPoint(r.TransformPoint(new Vector3(r.rect.xMin, r.rect.yMin, 0))).y);
            return b;
        }
        // The planning tip under the panels: a unit's wargear, a building's research (what the plan tabs are on).
        if (!shown.IsBuilding || shown.Upgrades.Any(x => x.IsResearch))
            Note(plan, PlanTip(p), 0, -PlanBottom() / S + 10, 800, 24);
        var planBottom = PlanBottom();
        plan.sizeDelta = new Vector2(800 * S, -planBottom);

        // Right, top to bottom: the panel of the button picked on the card, every key of the card in one table,
        // the card's conflicts, the game's tooltip. The picked button's row is the gold one in the table.
        var right = Scroll(_body, new Vector2(1, 0), new Vector2(1, 1), new Vector2(-InspW, 0), Vector2.zero, "inspector:" + _unit + "/" + _slot);
        ConflictBox(SubColumn(right)); // first: a clash is what needs fixing first
        var col = SubColumn(right);
        var table = SubColumn(right);
        _sideCol = SubColumn(right);
        KeysTable(table, shown, entries, p);
        _tipBox = null;
        _panelRows.Clear(); _panelBoxes.Clear(); _keyBoxRects.Clear();
        Entry entry = _slot != null && _slot.StartsWith("cmd:") && int.TryParse(_slot.Substring(4), out var cmdIdx) && cmdIdx >= 0 && cmdIdx < Commands.Length
            ? CommandEntry(cmdIdx) : entries.FirstOrDefault(x => x.Slot == _slot);
        try
        {
            if (entry == null && _slot != null && _slot.Contains(':') && BuildSlotInspector(col, shown, p)) { SlotTooltip(_sideCol, shown, p); CloseTipBox(); }
            else if (entry == null)
            {
                TooltipSection(_sideCol, "unit", shown.Id.Split('~')[0], shown.Name, false); // its text is on the card already
            }
            else if (entry.Command != null) { BuildCommandInspector(col, entry, p); CloseTipBox(); }
            else
            {
                BuildInspector(col, entry, p);
                TooltipSection(_sideCol, entry.OrderId != null && entry.OrderId.StartsWith("upg_") ? "upgrade" : "ability", entry.OrderId, entry.Name);
                CloseTipBox();
            }
        }
        finally { _sideCol = null; }
        FitContent(centre);
    }

    /// <summary>A vertical group inside a layout column (the column sizes it to what goes in).</summary>
    private static Transform SubColumn(Transform parent)
    {
        var go = new GameObject("Group", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(parent, false);
        var v = go.AddComponent<VerticalLayoutGroup>();
        v.spacing = 6; v.childForceExpandHeight = false; v.childForceExpandWidth = true;
        v.childControlHeight = true; v.childControlWidth = true;
        return go.transform;
    }

    /// <summary>The list's width (units and buildings of the open faction).</summary>
    private const float ListW = 320;

    /// <summary>Where the panel puts its conflicts and the game's tooltip (the right column on a unit's page).</summary>
    private static Transform _sideCol;

    private static void ListHeading(Transform list, string title)
    {
        var l = Label(list, I18n.T(title), 14, HudGold, TextAlignmentOptions.BottomLeft, 26);
        l.characterSpacing = 6;
    }

    /// <summary>A vertical column inside a ScrollPane's content, from y (negative, from the top) down.</summary>
    private static Transform InspectorColumn(RectTransform content, float y)
    {
        var go = new GameObject("Panel", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(content, false);
        var r = go.GetComponent<RectTransform>();
        r.anchorMin = new Vector2(0, 1); r.anchorMax = new Vector2(0, 1); r.pivot = new Vector2(0, 1);
        r.anchoredPosition = new Vector2(0, y);
        r.sizeDelta = new Vector2(800 * S, 0);
        var v = go.AddComponent<VerticalLayoutGroup>();
        v.spacing = 6; v.childForceExpandHeight = false; v.childForceExpandWidth = true;
        v.childControlHeight = true; v.childControlWidth = true;
        go.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        return go.transform;
    }

    /// <summary>Every key of the shown card in one table: the button, its key on this unit only, its key on every
    /// unit. A click on a key changes it; a click on the name opens its panel. The picked row is the gold one.</summary>
    private static void KeysTable(Transform col, CatalogUnit unit, List<Entry> entries, Profile p)
    {
        Header(col, "Keys on this card");
        var head = Row(col, 20);
        head.GetComponent<HorizontalLayoutGroup>().padding = new RectOffset { left = 46 };
        Label(head, "ACTION", 12, Dim, TextAlignmentOptions.Left, 20, 214);
        var unitOnly = Label(head, I18n.T($"{unit.Name} only").ToUpperInvariant(), 12, Dim, TextAlignmentOptions.Center, 20, 140);
        unitOnly.enableWordWrapping = false; Clip(unitOnly);
        Label(head, I18n.T(unit.IsBuilding ? "every building" : "every unit").ToUpperInvariant(), 12, Dim, TextAlignmentOptions.Center, 20, 140);
        Label(head, "", 12, Dim, TextAlignmentOptions.Center, 20, 80);
        var rows = entries.ToList();
        if (!unit.IsBuilding) rows.AddRange(Enumerable.Range(0, Commands.Length).Select(CommandEntry));
        foreach (var e in rows)
        {
            var sel = e.Slot == _slot;
            var r = Row(col, sel ? 38 : 34);
            var rt = r.GetComponent<RectTransform>();
            var h = r.GetComponent<HorizontalLayoutGroup>();
            h.padding = new RectOffset { left = 8, right = 8, top = 3, bottom = 3 }; h.childAlignment = TextAnchor.MiddleLeft;
            var bg = Box(r, "RowBg", sel ? Hex("241E12", 0.92f) : new Color(1, 1, 1, rows.IndexOf(e) % 2 == 0 ? 0.025f : 0f));
            bg.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            Place(bg, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            if (sel) { Hairline(bg, new Color(Gold.r, Gold.g, Gold.b, 0.50f), 1f); LeftAccent(bg, Gold, 3f); }
            var slot = e.Slot;
            bg.gameObject.AddComponent<Button>().onClick.AddListener((UnityAction)(() => { _slot = slot; Refresh(); }));
            var ic = Box(r, "Icon", Color.white, Icon(e.Icon, e.Icon2));
            if (ic.GetComponent<Image>().sprite == null) ic.GetComponent<Image>().color = Clear;
            ic.GetComponent<Image>().raycastTarget = false;
            var ile = ic.gameObject.AddComponent<LayoutElement>(); ile.preferredWidth = 30; ile.preferredHeight = 30;
            var isModCmd = e.Command != null && ModCommands.ContainsKey(e.Command);
            var rowLocked = p.Disabled || (p.UnfairOff && isModCmd);
            var nm = Label(r, e.Name ?? e.OrderId, sel ? 16 : 15, rowLocked ? Dim : sel ? GoldLight : Text, TextAlignmentOptions.Left, 30, 200);
            nm.enableWordWrapping = false; Clip(nm);
            var bad = !rowLocked && _badKeys.Contains(e.Slot);
            if (e.Command != null)
            {
                KeyCell(r, "—", false, false, null, sel);
                var (k, _) = CommandKey(e, p);
                var mine = !rowLocked && e.Command.Length > 0 && (p.GameActionKeys.ContainsKey(e.Command) || isModCmd && k.Valid);
                Action click = null;
                if (!rowLocked)
                {
                    if (ModCommands.TryGetValue(e.Command, out var mc))
                        click = () => StartCapture($"Key for {e.Name}", false, (c, _) => Edit(pp => mc.set(pp, c.Valid ? c.ToProfileString() : "")));
                    else if (e.Command.Length > 0) { var path = e.Command; click = () => CaptureActionKey($"{e.Name} (game command {path})", path); }
                }
                KeyCell(r, k.Valid ? k.ToString() : "—", mine, bad, click, sel);
            }
            else if (e.Passive)
            {
                KeyCell(r, "—", false, false, null, sel);
                KeyCell(r, "no key", false, false, null, sel);
            }
            else
            {
                var orderId = e.OrderId;
                var own = UnitKey(p, _unit, orderId);
                KeyCell(r, own.Valid ? own.ToString() : "—", own.Valid, bad && own.Valid,
                    rowLocked ? null : () => StartCapture($"Key for {e.Name ?? orderId} ({unit.Name} only)", false, (c, _) => Edit(pp => SetUnitKey(pp, _unit, orderId, c))), sel);
                var box = SlotBox(p, e.Slot, own.Valid);
                KeyCell(r, StripColor(box.Shown), !rowLocked && box.Shown != null && box.Shown.Contains("#F0CA6A"), bad && !own.Valid, box.Click, sel, own.Valid);
                if (!rowLocked && own.Valid) Button(r, "Reset", () => Edit(pp => SetUnitKey(pp, _unit, orderId, default)), 80, 30);
            }
            _ = rt;
        }
        if (unit.IsBuilding) return;
        // The wargear menu's buttons: one game key each (Wargear_Slot_n), the same on every unit.
        var grid = WargearMenuGrid(unit);
        if (grid.Count == 0) return;
        var wl = Label(col, "WARGEAR MENU", 12, Dim, TextAlignmentOptions.BottomLeft, 24);
        wl.characterSpacing = 4;
        for (var i = 0; i < Math.Min(10, grid.Count); i++)
        {
            var up = grid[i].up;
            var path = $"InGameCommandsWargear/Wargear_Slot_{i}";
            var r = Row(col, 36);
            var h = r.GetComponent<HorizontalLayoutGroup>();
            h.padding = new RectOffset { left = 8, right = 8, top = 2, bottom = 2 }; h.childAlignment = TextAnchor.MiddleLeft;
            var ic = Box(r, "Icon", Color.white, Icon(up.Icon));
            if (ic.GetComponent<Image>().sprite == null) ic.GetComponent<Image>().color = Clear;
            ic.GetComponent<Image>().raycastTarget = false; ic.GetComponent<Image>().preserveAspect = true;
            var ile = ic.gameObject.AddComponent<LayoutElement>(); ile.preferredWidth = 30; ile.preferredHeight = 30;
            var nm = Label(r, up.Name ?? up.Id, 15, p.Disabled ? Dim : Text, TextAlignmentOptions.Left, 30, 200);
            nm.enableWordWrapping = false; Clip(nm);
            KeyCell(r, "—", false, false, null, false);
            var (k, km) = ActionKey(p, path);
            var n = i + 1;
            KeyCell(r, string.IsNullOrEmpty(k) ? "—" : k, km, !p.Disabled && _conflicted.Contains("game:" + path),
                p.Disabled ? null : () => CaptureActionKey($"Wargear menu button {n} (game command {path})", path), false);
        }
    }

    /// <summary>One key of the keys table: game's chamfered/brass frame when set, red when it clashes, struck
    /// through when the other key wins.</summary>
    private static void KeyCell(Transform row, string text, bool mine, bool bad, Action click, bool big, bool overridden = false)
    {
        var shown = text == "Unbound" ? "—" : text;
        var empty = shown == "—" || shown == "no key";
        if (shown == "no key") shown = I18n.T(shown); // styled below: translated before the tags
        var colour = click == null ? "#625E57" : bad ? "#FF8C7A" : mine ? "#E8C772" : empty ? "#625E57" : "#E8E3D9";
        var label = overridden ? $"<color=#625E57><s>{shown}</s></color>" : $"<color={colour}>{(empty ? shown : $"<b>{shown}</b>")}</color>";
        var fill = click == null ? Well : bad ? BadBg : mine ? GoldDark : empty ? Well : Panel2;
        var b = Button(row, label, () => click?.Invoke(), 140, big ? 32 : 28, fill);
        var l = b.GetComponentInChildren<TextMeshProUGUI>();
        l.fontSize = big ? 17 : 15; l.enableWordWrapping = false;
        var rt = b.GetComponent<RectTransform>();
        if (bad && click != null) Frame(rt, "Generic_Frame_ChamferedEdge_5px", 2.2f, Bad);
        else if (mine && click != null) ActiveFrame(rt);
        else if (empty || click == null) Frame(rt, "Generic_Frame_ChamferedEdge_5px", 2.2f, Line);
    }

    private static void UnitRow(Transform parent, CatalogUnit unit, bool on, Action pick)
    {
        var b = Button(parent, "", pick, 280, 38, on ? Hex("241E12", 0.92f) : Clear);
        var r = b.GetComponent<RectTransform>();
        if (on) { Hairline(r, new Color(Gold.r, Gold.g, Gold.b, 0.50f), 1f); LeftAccent(r, Gold, 3f); }
        var s = Icon(unit.Portrait);
        if (s != null)
        {
            var img = Box(r, "Portrait", Color.white, s);
            img.GetComponent<Image>().preserveAspect = true;
            Place(img, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(8, -16), new Vector2(40, 16));
        }
        var l = Label(r, unit.Name, 15, on ? GoldLight : Text, TextAlignmentOptions.Left);
        Place(l.rectTransform, Vector2.zero, Vector2.one, new Vector2(48, 0), new Vector2(-4, 0));
        var conflicts = ConflictCount(unit, Engine.Profile);
        var right = -6f;
        if (conflicts > 0) right = Chip(r, conflicts.ToString(), on ? Hex("A83224") : BadBg, Hex("FF8C7A"), right);
        l.rectTransform.offsetMax = new Vector2(right - 4, 0);
        l.enableWordWrapping = false; Clip(l);
    }

    /// <summary>A small filled chip at the right of a row, ending at x (negative, from the right). Returns where it starts.</summary>
    private static float Chip(RectTransform row, string text, Color fill, Color color, float x)
    {
        var w = 14 + 8 * text.Length;
        var c = Box(row, "Chip", fill);
        c.GetComponent<Image>().raycastTarget = false;
        Place(c, new Vector2(1, 0.5f), new Vector2(1, 0.5f), new Vector2(x - w, -9), new Vector2(x, 9));
        var t = Label(c, text, 12, color, TextAlignmentOptions.Center);
        t.enableWordWrapping = false; t.raycastTarget = false;
        Place(t.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        return x - w - 4;
    }

    /// <summary>How many keys clash on this unit's card (what its page lists under Key conflicts).</summary>
    private static int ConflictCount(CatalogUnit unit, Profile p)
    {
        var shownUnit = _unit;
        var bad = _badKeys.ToList();
        var list = _cardConflicts.ToList();
        try
        {
            _unit = unit.Id;
            _badKeys.Clear(); _cardConflicts.Clear();
            ComputeConflicts(unit, CardOfUnit(), p);
            return _cardConflicts.Count;
        }
        catch { return 0; }
        finally
        {
            _unit = shownUnit;
            _badKeys.Clear(); foreach (var x in bad) _badKeys.Add(x);
            _cardConflicts.Clear(); _cardConflicts.AddRange(list);
        }
    }

    // ---------- the HUD card (InGameHud prefab "NewActionGrid": 800 x 470 at the game's reference size) ----------

    /// <summary>The inspector's width: what the window leaves beside the list and the card (420 at least).</summary>
    private static float InspW
    {
        get
        {
            // The canvas size under CanvasScaler (1920 x 1080 reference, width / height matched half and half).
            var w = Math.Max(1, Screen.width); var h = Math.Max(1, Screen.height);
            var scale = Mathf.Pow(2, Mathf.Lerp(Mathf.Log(w / 1920f, 2), Mathf.Log(h / 1080f, 2), 0.5f));
            var bodyW = w / scale - 48 - 32;
            return Math.Max(420, bodyW - ListW - 16 - 800 * S - 34 - 16);
        }
    }

    private const float S = 0.8f; // scale of the card (the game's own reference pixels x S)
    private const float Sg = 0.64f; // the default card on the Global tab (it shares a column with the game keys)

    /// <summary>A rect in the game's card coordinates (x right, y down from the top-left), scaled.</summary>
    private static void At(RectTransform r, float x, float y, float w, float h) =>
        Place(r, new Vector2(0, 1), new Vector2(0, 1), new Vector2(x * S, -(y + h) * S), new Vector2((x + w) * S, -y * S));

    private static RectTransform HudBox(Transform parent, string name, string sprite, Color tint, float x, float y, float w, float h)
    {
        var s = sprite == null ? null : HudSprite(sprite);
        var r = Box(parent, name, s != null || sprite == null ? tint : new Color(0.1f, 0.1f, 0.11f, 0.95f), s);
        r.GetComponent<Image>().raycastTarget = false;
        At(r, x, y, w, h);
        return r;
    }

    private static void BuildCard(RectTransform card, CatalogUnit unit, List<Entry> entries, Profile p)
    {
        var grey = new Color(0.78f, 0.78f, 0.78f, 1);
        // Orders row (ActionGridContainer).
        HudBox(card, "ActionsBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", grey, 0, 0, 670, 140);
        // The data grid in the orders row; abilities of pre-installed upgrades in the skills row, as in the HUD.
        var actionRow = entries.Where(e => !e.FromUpgrade).ToList();
        var granted = unit.IsBuilding ? new List<Entry>() : entries.Where(e => e.FromUpgrade).ToList();
        if (unit.IsBuilding) actionRow = entries;
        // The game puts the melee / ranged toggle in the orders row when the grid leaves room (its N button).
        if (!unit.IsBuilding && actionRow.Count < 5) actionRow.Add(CommandEntry(3));
        for (var i = 0; i < 5; i++)
        {
            if (i < actionRow.Count) HudButton(card, actionRow[i], p, 10 + 130 * i, 10, 120, 120);
            else HudBox(card, "Inset", "SM_HUD_INFO_SKILLS_INSET_FRAME", Color.white, 10 + 130 * i, 10, 120, 120);
        }

        if (!unit.IsBuilding)
        {
            // Stance column (StancesContainer, right): the three stances, the attach button at the bottom.
            HudBox(card, "StancesBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", grey, 670, 0, 130, 470);
            for (var i = 0; i < 3; i++) HudButton(card, CommandEntry(i), p, 680, 10 + 105 * i, 110, 100);
            HudButton(card, CommandEntry(4), p, 680, 340, 110, 120);
        }

        if (unit.IsBuilding) return;

        // Skills & upgrades (PRIMARY_UpgradeSlotsSection): title bar, then the slots.
        HudBox(card, "TitleBg", "SM_HUD_BOX_BACKGROUND_THIN", Color.white, 0, 140, 670, 50);
        HudBox(card, "TitleFrame", "SM_HUD_INFO_SKILLS_HEADER3", new Color(0.8f, 0.8f, 0.8f, 1), 0, 140, 670, 50);
        var title = Label(card, Loca.First(unit.IsBuilding ? "RESEARCH" : "WARGEAR", unit.IsBuilding ? "research_title" : "upgrade_grid_title").ToUpperInvariant(),
            26, HudGold, TextAlignmentOptions.Center);
        At(title.rectTransform, 60, 142, 550, 46);
        var u = Bindings.CommandAnywhere("ToggleUpgradeMenu");
        if (u.key.Valid) KeyBadge(card, u.key.ToShortString(), false, 12, 147, 40, 36);
        var plus = HudBox(card, "Plus", "Icon_UpgradeSlot_AddIcon_Small", HudGold, 622, 149, 34, 32);
        plus.GetComponent<Image>().preserveAspect = true;

        HudBox(card, "SlotsBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", new Color(0.73f, 0.73f, 0.73f, 1), 0, 190, 670, 140);
        // Each slot as the game fills it: a planned upgrade in the slot that offers it, else the pre-installed
        // upgrade (its ability button when it grants one), else an empty slot.
        var (planned, planIdx, at) = WargearPlan(unit, p);
        var keys = PlannedAbilityKeys(unit, planned, p);
        var g = new Queue<Entry>(granted.Where(e => !e.Unbought));
        var visible = VisibleSlots(unit);
        for (var v = 0; v < 5; v++)
        {
            float x = 10 + 130 * v, y = 200;
            if (v >= visible.Count)
            {
                // Abilities of pre-installed upgrades the data doesn't tie to a slot, then empty insets.
                if (g.Count > 0) HudButton(card, g.Dequeue(), p, x, y, 120, 120);
                else HudBox(card, "Inset", "SM_HUD_INFO_SKILLS_INSET_FRAME", Color.white, x, y, 120, 120);
                continue;
            }
            var i = visible[v];
            var n = Array.IndexOf(at, i);
            if (n >= 0)
            {
                var up = unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, planned[n], StringComparison.OrdinalIgnoreCase));
                var sel = "plan:" + planIdx[n];
                var (kt, km) = keys[n];
                var ps = HudSlot(card, "Planned", up?.Icon, kt, km, 0.5f, x, y, 120, 120, () => { _slot = sel; Refresh(); }, up?.Name ?? planned[n], null, sel);
                var flat = planIdx[n]; var uid = unit.Id;
                var pid = planned[n];
                // Right click: out of the plan; the panel then shows it as an option (click it to plan it again).
                RightClick(ps, "Planned|" + sel, () => { _slot = "opt:" + pid; Edit(pp => RemovePlanItem(pp, uid, flat)); });
                NumberTag(card, $"#{n + 1}", x + 4, y + 4);
                continue;
            }
            var pre = i < unit.SlotPre.Count ? unit.SlotPre[i] : null;
            if (pre != null && g.Count > 0) { HudButton(card, g.Dequeue(), p, x, y, 120, 120); continue; }
            if (pre != null && unit.Preinstalled.TryGetValue(pre, out var pu)) { HudSlot(card, "Installed", pu.Icon, null, false, 1f, x, y, 120, 120, null, pu.Name); continue; }
            HudBox(card, "Slot", "SM_HUD_BUTTON _SLOT", new Color(1, 1, 1, 0.55f), x, y, 120, 120);
            var add = HudBox(card, "Add", "Icon_UpgradeSlot_AddIcon_Small", new Color(0.37f, 0.36f, 0.36f, 1), x + 40, y + 40, 40, 40);
            add.GetComponent<Image>().preserveAspect = true;
        }
        AttachedRow(card, p, false);
    }

    /// <summary>The card's bottom row: the attached unit's abilities (the game's Order_Slot_10 to 14). Empty dark
    /// insets with their keys on a unit's card (no unit attached here); editable slots on the default card.</summary>
    private static void AttachedRow(RectTransform card, Profile p, bool editable)
    {
        HudBox(card, "AttachedBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", new Color(0.6f, 0.6f, 0.6f, 1), 0, 330, 670, 140);
        for (var i = 0; i < 5; i++)
        {
            var slot = $"Order_Slot_{10 + i}";
            string g = null;
            var mine = !p.Disabled && p.GenericUnitLayout.TryGetValue(slot, out g) && !string.IsNullOrWhiteSpace(g);
            var key = mine ? Chord.Parse(g) : Bindings.SlotChordAnywhere(slot);
            float x = 10 + 130 * i, y = 340;
            if (editable)
            {
                var n = i + 1;
                HudSlot(card, slot, null, key.Valid ? key.ToShortString() : "", mine, p.Disabled ? 0.45f : 1f, x, y, 120, 120,
                    p.Disabled ? null : () => StartCapture($"Default key: attached unit ability {n} ({slot}), every unit", false,
                        (c, _) => Edit(pp => { if (c.Valid) pp.GenericUnitLayout[slot] = c.ToProfileString(); else pp.GenericUnitLayout.Remove(slot); })),
                    $"Attached {n}", "slot:" + slot);
                continue;
            }
            HudBox(card, "Inset", "SM_HUD_INFO_SKILLS_INSET_FRAME", new Color(1, 1, 1, 0.8f), x, y, 120, 120);
            if (key.Valid)
            {
                var b = KeyBadge(card, key.ToShortString(), mine, 0, 0, 0, 0);
                var bw = Math.Max(32, 14 + 13 * key.ToShortString().Length);
                At(b, x + 120 - bw, y + 120 - 35, bw, 35);
                b.GetComponentInChildren<TextMeshProUGUI>().color = new Color(0.55f, 0.55f, 0.55f, 1);
            }
        }
    }

    /// <summary>One command button (InGameHud UnitSkill prefab): slot background, icon, key badge bottom-right.</summary>
    private static void HudButton(RectTransform card, Entry e, Profile p, float x, float y, float w, float h)
    {
        var selected = e.Slot == _slot;
        var root = HudBox(card, e.Slot, "SM_HUD_BUTTON _SLOT", Color.white, x, y, w, h);
        var img = root.GetComponent<Image>();
        img.raycastTarget = true;
        var b = root.gameObject.AddComponent<Button>();
        var slot = e.Slot;
        b.onClick.AddListener((UnityAction)(() => { _slot = slot; Refresh(); }));
        var shade = Box(root, "Shading", new Color(0.80f, 0.76f, 0.76f, 1), HudSprite("MAINMENU_BUTTON_BG_FRAME"));
        shade.GetComponent<Image>().raycastTarget = false;
        if (shade.GetComponent<Image>().sprite == null) shade.GetComponent<Image>().color = Clear;
        Place(shade, Vector2.zero, Vector2.one, new Vector2(2, 2), new Vector2(-2, -2));
        var isModCmd = e.Command != null && ModCommands.ContainsKey(e.Command);
        var locked = p.Disabled || (p.UnfairOff && isModCmd);
        var s = Icon(e.Icon, e.Icon2);
        var icon = Box(root, "Icon", s == null ? Clear : locked ? new Color(1, 1, 1, 0.45f) : e.Unbought ? new Color(1, 1, 1, 0.4f) : Color.white, s);
        icon.GetComponent<Image>().raycastTarget = false;
        icon.GetComponent<Image>().preserveAspect = true;
        Place(icon, Vector2.zero, Vector2.one, new Vector2(8 * S, 8 * S), new Vector2(-8 * S, -8 * S));
        if (s == null)
        {
            var nl = Label(root, e.Name ?? e.OrderId, 13, locked ? Dim : Text, TextAlignmentOptions.Center);
            Place(nl.rectTransform, Vector2.zero, Vector2.one, new Vector2(6, 22), new Vector2(-6, -6));
        }
        var (key, tier) = e.Command != null ? CommandKey(e, p) : Resolve(p, e);
        // A weapon's slot: the game's HUD shows no key there (its key does nothing for this unit).
        if (!e.Passive && key.Valid)
        {
            var badge = KeyBadge(root, key.ToShortString(), !locked && (e.Command != null ? p.GameActionKeys.ContainsKey(e.Command) || isModCmd : tier < Tier.Slot), 0, 0, 0, 0,
                !locked && _badKeys.Contains(e.Slot));
            Place(badge, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-Math.Max(32, 14 + 13 * key.ToShortString().Length) * S, 0), new Vector2(0, 35 * S));
        }
        if (selected)
        {
            var f = Box(root, "Selected", Gold, HudSprite("Generic_MenuTab_Frame"));
            f.GetComponent<Image>().raycastTarget = false;
            if (f.GetComponent<Image>().sprite == null) { f.GetComponent<Image>().color = new Color(Gold.r, Gold.g, Gold.b, 0.35f); }
            Place(f, Vector2.zero, Vector2.one, new Vector2(-3, -3), new Vector2(3, 3));
        }
    }

    /// <summary>The HUD's key badge (ControlsInfo): dark box, grey outline, grey text; gold when the mod sets the key.</summary>
    private static RectTransform KeyBadge(Transform parent, string text, bool mine, float x, float y, float w, float h, bool bad = false)
    {
        var r = Box(parent, "Key", Color.white, HudSprite("SM_HUD_BOX_BACKGROUND"));
        if (r.GetComponent<Image>().sprite == null) r.GetComponent<Image>().color = new Color(0.08f, 0.08f, 0.08f, 0.95f);
        r.GetComponent<Image>().raycastTarget = false;
        if (w > 0) At(r, x, y, w, h);
        var frame = Box(r, "Outline", new Color(0.32f, 0.32f, 0.32f, 1), HudSprite("GenericUI_OutlineFrame"));
        frame.GetComponent<Image>().raycastTarget = false;
        if (bad) frame.GetComponent<Image>().color = Bad;
        if (frame.GetComponent<Image>().sprite == null) frame.GetComponent<Image>().color = bad ? Bad : Clear;
        Place(frame, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        var l = Label(r, text, 20, bad ? Bad : mine ? GoldLight : Engine.Profile?.Disabled == true ? new Color(0.55f, 0.55f, 0.55f, 1) : new Color(0.75f, 0.75f, 0.75f, 1), TextAlignmentOptions.Center);
        l.enableWordWrapping = false;
        Place(l.rectTransform, Vector2.zero, Vector2.one, new Vector2(2, 0), new Vector2(-2, 0));
        return r;
    }

    // ---------- upgrade plan ----------

    /// <summary>For each planned upgrade: the key its ability will have. The game puts a bought upgrade's ability
    /// in the next free ability slot of the card, so it depends on the buying order, unless the ability has a key
    /// of its own (an ability override). Empty for an upgrade without an ability.</summary>
    private static List<(string text, bool mine)> PlannedAbilityKeys(CatalogUnit unit, List<string> plan, Profile p)
    {
        // From the data, not from a card seen in battle (that unit may have bought some already).
        var next = unit.FirstOptionSlot;
        var result = new List<(string, bool)>();
        foreach (var id in plan)
        {
            var up = unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
            var ab = up?.Abilities.FirstOrDefault();
            if (ab == null) { result.Add(("", false)); continue; }
            var slot = $"Order_Slot_{next}";
            next += up.Abilities.Count;
            if (UnitCatalog.IsPassive(ab.OrderId)) { result.Add(("", false)); continue; } // the game shows no key for it
            var (key, tier) = Resolve(p, new Entry { Slot = slot, OrderId = ab.OrderId });
            result.Add((key.Valid ? key.ToShortString() : "", tier < Tier.Slot));
        }
        return result;
    }

    /// <summary>For each plan item, the upgrade slot it goes in: the first free slot offering it (-1: none).</summary>
    private static int[] PlanSlots(CatalogUnit unit, List<string> plan)
    {
        var taken = new bool[unit.SlotOptions.Count];
        var result = new int[plan.Count];
        for (var k = 0; k < plan.Count; k++)
        {
            result[k] = -1;
            for (var i = 0; i < taken.Length; i++)
                if (!taken[i] && unit.SlotOptions[i].Contains(plan[k], StringComparer.OrdinalIgnoreCase)) { taken[i] = true; result[k] = i; break; }
        }
        return result;
    }

    /// <summary>The plan item (index into <paramref name="plan"/>) holding the slot that offers <paramref name="id"/>,
    /// when every slot offering it is taken by the plan (a unit gets one upgrade per slot); -1 when one is free.</summary>
    private static int SlotHolder(CatalogUnit unit, List<string> plan, int[] at, string id)
    {
        var holder = -1;
        for (var i = 0; i < unit.SlotOptions.Count; i++)
        {
            if (!unit.SlotOptions[i].Contains(id, StringComparer.OrdinalIgnoreCase)) continue;
            var n = Array.IndexOf(at, i);
            if (n < 0) return -1;
            if (holder < 0) holder = n;
        }
        return holder;
    }

    /// <summary>The wargear part of the plan (research left out): the items, their indexes in the whole plan,
    /// and the slot each goes in (-1: none left).</summary>
    private static (List<string> mine, List<int> idx, int[] at) WargearPlan(CatalogUnit unit, Profile p)
    {
        var plan = p.PlanFor(unit.Id, _plan);
        var idx = Enumerable.Range(0, plan.Count).Where(k => !UnitCatalog.IsResearch(plan[k])).ToList();
        var mine = idx.Select(k => plan[k]).ToList();
        return (mine, idx, PlanSlots(unit, mine));
    }

    /// <summary>The key a HUD slot shows for a game action ("Map/Action"): the mod's when the profile sets one (and mod isn't disabled).</summary>
    private static (string text, bool mine) ActionKey(Profile p, string path)
    {
        if (!p.Disabled && p.GameActionKeys.TryGetValue(path, out var v) && !string.IsNullOrWhiteSpace(v))
            return (v == GameActions.None ? "-" : Chord.Parse(v).ToShortString(), true);
        if (_gameKeyText.TryGetValue(path, out var t)) return (t, false);
        t = "";
        try
        {
            foreach (var asset in Bindings.InputAssets())
            {
                var a = asset?.FindAction(path, false);
                if (a == null) continue;
                var ch = Bindings.ReadChords(a);
                if (ch.Count > 0) { t = ch[0].ToShortString(); break; }
            }
        }
        catch (Exception e) { Plugin.Dbg($"Editor: key of {path}: {e.Message}"); }
        _gameKeyText[path] = t;
        return (t, false);
    }

    private static void CaptureActionKey(string label, string path) => StartCapture(label, false,
        (c, _) => Edit(pp => SetGameKey(pp, path, c.Valid ? c.ToProfileString() : ""))); // Clear: no key

    /// <summary>A HUD slot: frame, icon (or its name when there's no icon), key badge bottom-right; clickable when click is set.</summary>
    private static RectTransform HudSlot(RectTransform area, string name, string icon, string key, bool keyMine, float alpha,
        float x, float y, float w, float h, Action click, string text = null, string conflictId = null, string selectId = null)
    {
        var root = HudBox(area, name, "SM_HUD_BUTTON _SLOT", Color.white, x, y, w, h);
        if (click != null)
        {
            if ((selectId ?? conflictId) != null) _clicks[$"{name}|{selectId ?? conflictId}"] = click;
            root.GetComponent<Image>().raycastTarget = true;
            root.gameObject.AddComponent<Button>().onClick.AddListener((UnityAction)(() => click()));
        }
        var disabled = Engine.Profile?.Disabled == true;
        var s = Icon(icon);
        var ic = Box(root, "Icon", s == null ? Clear : new Color(1, 1, 1, disabled ? Math.Min(alpha, 0.45f) : alpha), s);
        ic.GetComponent<Image>().raycastTarget = false;
        ic.GetComponent<Image>().preserveAspect = true;
        Place(ic, Vector2.zero, Vector2.one, new Vector2(8 * S, 8 * S), new Vector2(-8 * S, -8 * S));
        if (s == null && !string.IsNullOrEmpty(text))
        {
            var l = Label(root, text, 12, disabled ? Dim : Text, TextAlignmentOptions.Center);
            l.raycastTarget = false;
            Place(l.rectTransform, Vector2.zero, Vector2.one, new Vector2(4, 4), new Vector2(-4, -4));
        }
        if (!string.IsNullOrEmpty(key))
        {
            var b = KeyBadge(root, key, !disabled && keyMine, 0, 0, 0, 0, !disabled && conflictId != null && _badKeys.Contains(conflictId));
            Place(b, new Vector2(1, 0), new Vector2(1, 0), new Vector2(-Math.Max(32, 14 + 13 * key.Length) * S, 0), new Vector2(0, 35 * S));
        }
        if ((selectId ?? conflictId) != null && _slot == (selectId ?? conflictId)) SelectedFrame(root);
        return root;
    }

    private static void SelectedFrame(RectTransform root)
    {
        var f = Box(root, "Selected", Gold, HudSprite("Generic_MenuTab_Frame"));
        f.GetComponent<Image>().raycastTarget = false;
        if (f.GetComponent<Image>().sprite == null) f.GetComponent<Image>().color = new Color(Gold.r, Gold.g, Gold.b, 0.35f);
        Place(f, Vector2.zero, Vector2.one, new Vector2(-3, -3), new Vector2(3, 3));
    }

    /// <summary>A small antique-bronze tag (plan position, count) at the top-left of a slot.</summary>
    private static void NumberTag(RectTransform area, string text, float x, float y, float w = 34)
    {
        var nb = HudBox(area, "Num", null, ActiveFill, x, y, w, 24);
        Hairline(nb, new Color(Gold.r, Gold.g, Gold.b, 0.55f), 1f);
        var n = Label(nb, text, 18, GoldLight, TextAlignmentOptions.Center);
        n.enableWordWrapping = false; n.raycastTarget = false;
        Place(n.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
    }

    /// <summary>A HUD panel's title bar (key badge left, as on the wargear title), in card pixels.</summary>
    private static void PanelTitle(RectTransform area, string title, string key, bool mine, float x, float y, float w)
    {
        var strip = HudBox(area, "TitleStrip", "HUD_TOOLTIP_INNER_FRAME_HEADER", new Color(1, 1, 1, 0.9f), x, y, w, 50);
        var si = strip.GetComponent<Image>();
        if (si.sprite != null && si.sprite.border != Vector4.zero) { si.type = Image.Type.Sliced; si.pixelsPerUnitMultiplier = 2f; }
        si.preserveAspect = false;
        var t = Label(area, title.ToUpperInvariant(), 20, HudGold, TextAlignmentOptions.Left, font: _headerFont);
        t.enableWordWrapping = false; t.raycastTarget = false; t.characterSpacing = 4;
        At(t.rectTransform, x + (string.IsNullOrEmpty(key) ? 18 : 64), y + 2, w - 220, 46);
        if (!string.IsNullOrEmpty(key)) KeyBadge(area, key, mine, x + 12, y + 7, 40, 36);
    }

    private static void PanelBg(RectTransform area, float x, float y, float w, float h) =>
        HudBox(area, "PanelBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", new Color(0.73f, 0.73f, 0.73f, 1), x, y, w, h);

    private static void Note(RectTransform area, string text, float x, float y, float w, float h = 40)
    {
        var l = Label(area, text, 13, Dim, TextAlignmentOptions.TopLeft);
        l.raycastTarget = false;
        At(l.rectTransform, x, y, w, h);
    }

    /// <summary>The plan the editor shows and edits (1 to 3), each bought with its own key.</summary>
    private static int _plan = 1;

    /// <summary>"Plan 1 · 2 · 3" tabs from x (card pixels); a plan with items shows a dot. Returns where they end.</summary>
    private static float PlanTabs(RectTransform area, string unitId, Profile p, float x, float y)
    {
        var locked = p.UnfairOff;
        for (var n = 1; n <= 3; n++)
        {
            var k = n;
            var has = p.PlanFor(unitId, n).Count > 0;
            var w = n == 1 ? 74 : 46;
            var b = Button(area, (n == 1 ? "Plan 1" : n.ToString()) + (has ? " •" : ""), locked ? () => { } : () => { _plan = k; _slot = null; Refresh(); },
                w, 26, locked ? Off : Panel2, active: !locked && _plan == n);
            if (locked) b.GetComponentInChildren<TextMeshProUGUI>().color = Dim;
            var brt = b.GetComponent<RectTransform>();
            At(brt, x, y, w / S, 26 / S);
            HoverTip(brt, "Upgrade and research plan bought in order (as far as resources allow) when you press the matching Buy upgrade plan hotkey.");
            x += w / S + 5;
        }
        return x;
    }

    /// <summary>"Clear plan", right-aligned so that it ends at x (card pixels).</summary>
    private static void ClearPlanButton(RectTransform area, string unitId, Profile p, float right, float y)
    {
        if (p.UnfairOff || p.PlanFor(unitId, _plan).Count == 0) return;
        var clr = Button(area, "Clear plan", () => Edit(pp => pp.Plans(_plan).Remove(UnitCatalog.PlanKey(unitId))), 100, 26);
        var crt = clr.GetComponent<RectTransform>();
        At(crt, right - 100 / S, y, 100 / S, 26 / S);
        HoverTip(crt, "Removes all items from this unit's current upgrade plan.");
    }

    private static void AddToPlan(Profile pp, string unit, string id)
    {
        unit = UnitCatalog.PlanKey(unit);
        if (!pp.Plans(_plan).TryGetValue(unit, out var l) || l == null) pp.Plans(_plan)[unit] = l = new List<string>();
        l.Add(id);
    }

    /// <summary>The unit's wargear menu as the game shows it: what its slots offer (with the menu's keys), arrows,
    /// then the slots with the plan in them. Clicking an upgrade plans it, as many times as slots offer it.</summary>
    private static void WargearPanel(RectTransform area, CatalogUnit unit, Profile p, float W)
    {
        _noSlot = new List<string>();
        var plan = p.PlanFor(unit.Id, _plan);
        var mineIdx = Enumerable.Range(0, plan.Count).Where(k => !UnitCatalog.IsResearch(plan[k])).ToList();
        var mine = mineIdx.Select(k => plan[k]).ToList();
        var toggle = Bindings.CommandAnywhere("ToggleUpgradeMenu");
        PanelTitle(area, "WARGEAR PLAN", null, false, 0, 0, W);
        _ = toggle;

        var grid = WargearMenuGrid(unit);
        PlanTabs(area, unit.Id, p, 240, 12); // in the title bar: always in view
        ClearPlanButton(area, unit.Id, p, W - 10, 12);
        var visible = VisibleSlots(unit);
        var columns = new Dictionary<int, int>();
        for (var v = 0; v < visible.Count; v++) columns[visible[v]] = v;
        var at = PlanSlots(unit, mine);
        var rows = grid.Count == 0 ? 1 : grid.Max(g => g.row) + 1;
        PanelBg(area, 0, 50, W, 10 + 100 * rows);
        if (grid.Count == 0) Note(area, "This unit has no wargear.", 20, 90, W - 40);
        for (var i = 0; i < grid.Count; i++)
        {
            var (up, col, row) = grid[i];
            float x = 10 + 100 * col, y = 60 + 100 * row;
            // One upgrade per slot (like the game): a chosen upgrade is outlined in gold; once every slot of its
            // group is taken, the group's other options are greyed out and accept nothing more.
            var group = unit.MenuGroups.FirstOrDefault(g =>
                columns.TryGetValue(g.FirstSlot, out var c0) && col >= c0 && col < c0 + Math.Max(1, g.Span));
            var slotIdx = group != null ? group.FirstSlot : (col < visible.Count ? visible[col] : -1);
            // A Double slot is two game slots with the same options: two picks, never the same one twice.
            var slots = slotIdx < 0 ? new List<int>() : Enumerable.Range(slotIdx, group != null ? Math.Max(1, group.Span) : 1)
                .Where(s => s < unit.SlotOptions.Count).ToList();
            var held = slots.Select(s => Array.IndexOf(at, s)).Where(n => n >= 0).ToList();
            var plannedPos = held.FirstOrDefault(n => string.Equals(mine[n], up.Id, StringComparison.OrdinalIgnoreCase), -1);
            var isChosen = plannedPos >= 0;
            var colTaken = held.Count >= slots.Count || isChosen;
            var isGreyed = held.Count >= slots.Count && !isChosen;
            // Fallback for data-anomaly upgrades outside any MenuGroup: cap by up.Max.
            var canAdd = slotIdx >= 0 ? !colTaken : mine.Count(id => string.Equals(id, up.Id, StringComparison.OrdinalIgnoreCase)) < up.Max;
            var (k, km) = i < 10 ? ActionKey(p, $"InGameCommandsWargear/Wargear_Slot_{i}") : ("", false);
            var duplicate = grid.Count(g => string.Equals(g.up.Id, up.Id, StringComparison.OrdinalIgnoreCase)) > 1;
            var sel = "opt:" + up.Id + (duplicate ? "@" + i : "");
            var oid = up.Id;
            var os = HudSlot(area, "Option", up.Icon, k, km, isGreyed ? 0.25f : 1f, x, y, 90, 90,
                () => { _slot = sel; if (canAdd) Edit(pp => AddToPlan(pp, unit.Id, oid)); else Refresh(); }, up.Name, sel, sel);
            if (isChosen)
            {
                Hairline(os, new Color(Gold.r, Gold.g, Gold.b, 0.55f), 1.5f);
                var removeIdx = mineIdx[plannedPos];
                RightClick(os, "Option|" + sel, () => Edit(pp => RemovePlanItem(pp, unit.Id, removeIdx)));
            }
        }

        var oy = 60 + 100 * rows;
        // The plan itself is on the card above (its slots, numbered); this block only shows what doesn't fit there.
        var homeless0 = Enumerable.Range(0, mine.Count).Count(k => at[k] < 0);
        if (visible.Count == 0 || homeless0 == 0 && !plan.Any(UnitCatalog.IsResearch)) return;
        // The plan: a header line inside the panel (title left, Clear right), then the slot row as the game shows
        // it under the menu: an arrow over each slot that takes an upgrade.
        PanelBg(area, 0, oy, W, 170);
        var ph = Label(area, "UPGRADE PLAN", 16, HudGold, TextAlignmentOptions.Left);
        ph.enableWordWrapping = false; ph.raycastTarget = false;
        At(ph.rectTransform, 14, oy + 6, 200, 28);
        var hint = Label(area, $"Plan {_plan}", 13, Dim, TextAlignmentOptions.Left);
        hint.enableWordWrapping = false; hint.raycastTarget = false;
        At(hint.rectTransform, 190, oy + 8, W - 190 - 150, 26);
        var keys = PlannedAbilityKeys(unit, mine, p);
        for (var v = 0; v < visible.Count; v++)
        {
            var i = visible[v];
            float x = 10 + 100 * v, y = oy + 72;
            if (unit.SlotOptions[i].Count > 0)
            {
                var arrow = HudBox(area, "Arrow", null, HudGold, x + 33, oy + 44, 24, 22);
                var arrowText = Label(arrow, "▼", 20, HudGold, TextAlignmentOptions.Center);
                arrow.GetComponent<Image>().color = Clear;
                Place(arrowText.rectTransform, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            }
            var n = Array.IndexOf(at, i);
            if (n >= 0)
            {
                var up = unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, mine[n], StringComparison.OrdinalIgnoreCase));
                var flat = mineIdx[n];
                var sel = "plan:" + flat;
                var (kt, kmine) = keys[n];
                // A click takes it out of the plan; the right panel still shows it (as an option).
                var pid = mine[n];
                HudSlot(area, "Planned", up?.Icon, kt, kmine, 0.6f, x, y, 90, 90,
                    () => { _slot = "opt:" + pid; Edit(pp => RemovePlanItem(pp, unit.Id, flat)); }, up?.Name ?? mine[n], null, sel);
                NumberTag(area, $"#{n + 1}", x + 4, y + 4);
            }
            else if (unit.SlotPre[i] != null && unit.Preinstalled.TryGetValue(unit.SlotPre[i], out var pu))
                HudSlot(area, "Installed", pu.Icon, null, false, 1f, x, y, 90, 90, null, pu.Name);
            else
            {
                HudBox(area, "Free", "SM_HUD_BUTTON _SLOT", new Color(1, 1, 1, 0.55f), x, y, 90, 90);
                var add = HudBox(area, "Add", "Icon_UpgradeSlot_AddIcon_Small", new Color(0.37f, 0.36f, 0.36f, 1), x + 27, y + 27, 36, 36);
                add.GetComponent<Image>().preserveAspect = true;
            }
        }
        // Planned upgrades no slot is left for (another planned upgrade holds the slot that offers them): shown after
        // the slots, framed red. The buy key skips them.
        var homeless = Enumerable.Range(0, mine.Count).Where(k => at[k] < 0).ToList();
        _noSlot = homeless.Select(k => mine[k]).ToList();
        for (var j = 0; j < homeless.Count; j++)
        {
            var n = homeless[j];
            float x = 10 + 100 * (visible.Count + j) + 20, y = oy + 72;
            if (x + 90 > W) break;
            var up = unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, mine[n], StringComparison.OrdinalIgnoreCase));
            var sel = "plan:" + mineIdx[n];
            var hid = mine[n]; var hflat = mineIdx[n];
            HudSlot(area, "NoSlot", up?.Icon, "", false, 0.6f, x, y, 90, 90,
                () => { _slot = "opt:" + hid; Edit(pp => RemovePlanItem(pp, unit.Id, hflat)); }, up?.Name ?? mine[n], null, sel);
            var frame = Box(area, "NoSlotFrame", Bad, HudSprite("GenericUI_OutlineFrame"));
            frame.GetComponent<Image>().raycastTarget = false;
            if (frame.GetComponent<Image>().sprite == null) frame.GetComponent<Image>().color = new Color(Bad.r, Bad.g, Bad.b, 0.3f);
            At(frame, x - 2, y - 2, 94, 94);
            NumberTag(area, $"#{n + 1}", x + 4, y + 4);
            var why = Label(area, "no slot", 14, Bad, TextAlignmentOptions.Center);
            why.raycastTarget = false;
            At(why.rectTransform, x, oy + 44, 90, 24);
        }

        // An older plan with research in it: research now belongs on its building.
        if (plan.Any(UnitCatalog.IsResearch))
        {
            var mv = Button(area, "Research to buildings", () => Edit(pp => MoveResearchToBuildings(pp, unit)), 170, 26);
            At(mv.GetComponent<RectTransform>(), W - 10 - 100 / S - 16 - 170 / S, oy + 6, 170 / S, 26 / S);
        }
    }

    /// <summary>The upgrade slots the HUD shows, in order (an attach buff's slot is hidden).</summary>
    private static List<int> VisibleSlots(CatalogUnit unit) =>
        Enumerable.Range(0, unit.SlotOptions.Count).Where(i => i >= unit.SlotHidden.Count || !unit.SlotHidden[i]).ToList();

    /// <summary>The wargear menu as the game lays it out: one Wargear_Slot button per upgrade option of each game
    /// upgrade slot, in the game's order. A Double slot is one game upgrade slot shown in two HUD columns: its
    /// options are spread over those columns once. Three separate slots that offer the same options each get
    /// their own buttons. This is the order Wargear_Slot_0, 1... addresses, so it must not group equal slots.</summary>
    private static List<(CatalogUpgrade up, int col, int row)> WargearMenuGrid(CatalogUnit unit)
    {
        var grid = new List<(CatalogUpgrade up, int col, int row)>();
        var visible = VisibleSlots(unit);
        var columns = new Dictionary<int, int>();
        for (var v = 0; v < visible.Count; v++) columns[visible[v]] = v;
        CatalogUpgrade Find(string id) => unit.Upgrades.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        foreach (var group in unit.MenuGroups)
        {
            if (!columns.TryGetValue(group.FirstSlot, out var col0)) continue;
            var span = Math.Max(1, Math.Min(group.Span, visible.Count - col0));
            for (var n = 0; n < group.Options.Count; n++)
            {
                var up = Find(group.Options[n]);
                if (up == null) continue;
                grid.Add((up, span > 1 ? col0 + n % span : col0, span > 1 ? n / span : n));
            }
        }
        // Anything the game slots don't list (a variant's upgrade, a data anomaly): below, left to right.
        // These have no game key of their own; keep them visible in the plan.
        var extraRow = grid.Count == 0 ? 0 : grid.Max(g => g.row) + 1;
        var k = 0;
        foreach (var up in unit.Upgrades)
            if (!up.IsResearch && !grid.Any(g => string.Equals(g.up.Id, up.Id, StringComparison.OrdinalIgnoreCase)))
            { grid.Add((up, k % 5, extraRow + k / 5)); k++; }
        return grid;
    }

    /// <summary>The building upgrade menu: slots offering the same options share them, spread row by row over
    /// those slots' columns (column = the slot's place in the slot row). Buildings have no Wargear_Slot actions.</summary>
    private static List<(CatalogUpgrade up, int col, int row)> WargearGrid(CatalogUnit unit)
    {
        var grid = new List<(CatalogUpgrade up, int col, int row)>();
        var visible = VisibleSlots(unit);
        var done = new HashSet<int>();
        CatalogUpgrade Find(string id) => unit.Upgrades.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
        for (var v = 0; v < visible.Count; v++)
        {
            var si = visible[v];
            if (done.Contains(si) || unit.SlotOptions[si].Count == 0) continue;
            var opts = unit.SlotOptions[si];
            var cols = Enumerable.Range(0, visible.Count).Where(c => !done.Contains(visible[c]) &&
                unit.SlotOptions[visible[c]].SequenceEqual(opts, StringComparer.OrdinalIgnoreCase)).ToList();
            foreach (var c in cols) done.Add(visible[c]);
            var n = 0;
            foreach (var id in opts)
            {
                var up = Find(id);
                if (up == null || grid.Any(g => g.up.Id == up.Id)) continue;
                grid.Add((up, cols[n % cols.Count], n / cols.Count));
                n++;
            }
        }
        // Anything the slots don't list (shouldn't happen): below, left to right.
        var extraRow = grid.Count == 0 ? 0 : grid.Max(g => g.row) + 1;
        var k = 0;
        foreach (var up in unit.Upgrades)
            if (!up.IsResearch && !grid.Any(g => g.up.Id == up.Id)) { grid.Add((up, k % 5, extraRow + k / 5)); k++; }
        return grid;
    }

    /// <summary>The menu's options in key order: the unit menu (see WargearMenuGrid) or a building's places
    /// (see WargearGrid).</summary>
    private static List<(CatalogUpgrade up, bool pre)> WargearOptions(CatalogUnit unit) =>
        (unit.IsBuilding ? WargearGrid(unit) : WargearMenuGrid(unit)).Select(g => (g.up, false)).ToList();

    private static void MoveResearchToBuildings(Profile pp, CatalogUnit unit)
    {
        var flat = pp.PlanFor(unit.Id, _plan);
        foreach (var r in flat.Where(UnitCatalog.IsResearch).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            var b = UnitCatalog.All().FirstOrDefault(x => x.IsBuilding && x.Faction == unit.Faction &&
                                                         x.Upgrades.Any(u => string.Equals(u.Id, r, StringComparison.OrdinalIgnoreCase)));
            if (b != null && !pp.PlanFor(b.Id, _plan).Contains(r, StringComparer.OrdinalIgnoreCase)) AddToPlan(pp, b.Id, r);
        }
        pp.Plans(_plan)[UnitCatalog.PlanKey(unit.Id)] = flat.Where(x => !UnitCatalog.IsResearch(x)).ToList();
    }

    /// <summary>A building's Production and Research panels as the game shows them, with their keys. Production
    /// slots set the game's production keys; research is clicked into the building's plan.</summary>
    /// <summary>A building's upgrade places, in order. Tiers of one upgrade (Sensorium I, II, III; Tomb Citadel II, III,
    /// IV) are one place: the game shows the next one in the same spot once the previous one is done, so they can't be
    /// planned. Upgrades that only share a name (three Power Generators) are separate places.</summary>
    private static List<List<CatalogUpgrade>> UpgradePlaces(CatalogUnit unit)
    {
        var ups = WargearOptions(unit).Where(o => !o.pre).Select(o => o.up).ToList();
        var places = new List<List<CatalogUpgrade>>();
        foreach (var up in ups)
        {
            var stem = UnitCatalog.StripTierNumeral(up.Name);
            // Same name but for the tier numeral, and the first of the chain has one too.
            var chain = stem == up.Name ? null : places.FirstOrDefault(pl =>
                UnitCatalog.StripTierNumeral(pl[0].Name) == stem && pl[0].Name != stem && pl.All(x => x.Name != up.Name));
            if (chain != null) chain.Add(up); else places.Add(new List<CatalogUpgrade> { up });
        }
        return places;
    }

    private static string ChainName(List<CatalogUpgrade> place) =>
        place.Count == 1 ? place[0].Name : $"{place[0].Name} → {place[place.Count - 1].Name.Substring(UnitCatalog.StripTierNumeral(place[0].Name).Length).Trim()}";

    private static void BuildingPanels(RectTransform area, CatalogUnit unit, Profile p)
    {
        const float W = 570;
        float y = 0;
        // A building's own upgrades (Power generators...): planned like a unit's; a chain of tiers is one place, not planned.
        var places = UpgradePlaces(unit);
        // A plan's number counts only what this building has: a plan can keep an item it no longer offers
        // (another faction's power generator, listed on every power node before 1.0.1).
        var has = new HashSet<string>(places.SelectMany(x => x).Select(x => x.Id).Concat(unit.Upgrades.Where(x => x.IsResearch).Select(x => x.Id)), StringComparer.OrdinalIgnoreCase);
        int Number(List<string> pl, int at) => pl.Take(at + 1).Count(has.Contains);
        if (places.Count > 0)
        {
            var uplan = p.PlanFor(unit.Id, _plan);
            PanelTitle(area, Loca.First("Upgrades", "upgrades_title", "hud_upgrades_title").ToUpperInvariant(), null, false, 0, y, W);
            var urows = (places.Count + 4) / 5;
            PanelBg(area, 0, y + 50, W, 10 + 110 * urows);
            for (var i = 0; i < places.Count; i++)
            {
                var up = places[i][0];
                var chain = places[i].Count > 1;
                var (k, km) = i < 4 ? ActionKey(p, $"InGameStructureCommands/Structure_Skill_{i}") : ("", false);
                var own = UnitKey(p, unit.Id, up.Id);
                if (own.Valid) (k, km) = (own.ToShortString(), true);
                float x = 10 + 110 * (i % 5), uy = y + 60 + 110 * (i / 5);
                var sel = "opt:" + up.Id;
                if (chain)
                {
                    HudSlot(area, "Upgrade", up.Icon, k, km, 1f, x, uy, 100, 100, () => { _slot = sel; Refresh(); }, ChainName(places[i]), null, sel);
                    continue;
                }
                // A click plans it, or takes it out when planned; the right panel shows it.
                var at = uplan.FindIndex(x2 => string.Equals(x2, up.Id, StringComparison.OrdinalIgnoreCase));
                var uid = up.Id;
                var us = HudSlot(area, "Upgrade", up.Icon, k, km, at >= 0 ? 1f : 0.75f, x, uy, 100, 100,
                    () => { _slot = sel; Edit(pp => { if (at >= 0) RemovePlanItem(pp, unit.Id, at); else AddToPlan(pp, unit.Id, uid); }); }, up.Name, null, sel);
                if (at >= 0)
                {
                    NumberTag(area, $"#{Number(uplan, at)}", x + 4, uy + 4);
                    RightClick(us, "Upgrade|" + sel, () => Edit(pp => RemovePlanItem(pp, unit.Id, at)));
                }
            }
            y += 50 + 10 + 110 * urows + 16;
        }
        if (unit.Production.Count > 0)
        {
            PanelTitle(area, Loca.First("Production", "production_title", "hud_production_title"), null, false, 0, y, W);
            var count = Math.Min(15, unit.Production.Count);
            var rows = (count + 4) / 5;
            PanelBg(area, 0, y + 50, W, 10 + 110 * rows);
            for (var i = 0; i < count; i++)
            {
                var pu = unit.Production[i];
                var cu = UnitCatalog.Get(pu.Id);
                var (k, km) = ProdKey(p, unit, i);
                var n = i + 1;
                var sel = "prod:" + i;
                HudSlot(area, "Unit", cu?.Portrait, k, km, 1f, 10 + 110 * (i % 5), y + 60 + 110 * (i / 5), 100, 100,
                    () => { _slot = sel; Refresh(); }, pu.Ids != null ? pu.Name : cu?.Name ?? pu.Name, sel);
            }
            y += 50 + 10 + 110 * rows + 16;
        }

        var research = unit.Upgrades.Where(x => x.IsResearch).ToList();
        if (research.Count == 0) return;
        var plan = p.PlanFor(unit.Id, _plan);
        PanelTitle(area, Loca.First("Research", "research_title"), null, false, 0, y, W);
        var rrows = (Math.Min(10, research.Count) + 4) / 5;
        PanelBg(area, 0, y + 50, W, 10 + 110 * rrows);
        for (var i = 0; i < research.Count && i < 10; i++)
        {
            var r = research[i];
            var at = plan.FindIndex(x => string.Equals(x, r.Id, StringComparison.OrdinalIgnoreCase));
            var (k, km) = i < 5 ? ActionKey(p, $"InGameStructureCommands/Structure_Research_{i}") : ("", false);
            float x = 10 + 110 * (i % 5), ry = y + 60 + 110 * (i / 5);
            var sel = "res:" + i;
            var rid = r.Id;
            var rs = HudSlot(area, "Research", r.Icon, k, km, at >= 0 ? 1f : 0.75f, x, ry, 100, 100,
                () => { _slot = sel; Edit(pp => { if (at >= 0) RemovePlanItem(pp, unit.Id, at); else AddToPlan(pp, unit.Id, rid); }); }, r.Name, sel);
            if (at >= 0)
            {
                NumberTag(area, $"#{Number(plan, at)}", x + 4, ry + 4);
                RightClick(rs, "Research|" + sel, () => Edit(pp => RemovePlanItem(pp, unit.Id, at)));
            }
        }
        // The plan's tabs in the title bar, as on the wargear plan; the plan tip goes under the panels.
        PlanTabs(area, unit.Id, p, 190, y + 12);
        ClearPlanButton(area, unit.Id, p, W - 10, y + 12);
    }

    /// <summary>The planning tip under a unit's wargear and a building's research.</summary>
    private static string PlanTip(Profile p) =>
        string.IsNullOrEmpty(p.BuyKey(_plan)) ? "M1 plans - M2 removes - buy key unbound (Global tab)"
            : $"M1 plans - M2 removes - {Chord.Parse(p.BuyKey(_plan)).ToLabel()} buys";

    /// <summary>A builder's build menu: the structures in the game's order, with the build menu keys.</summary>
    private static void BuildMenuPanel(RectTransform area, CatalogUnit unit, Profile p, float x0, float W)
    {
        // The game's grid: five columns, two rows (the ten slot keys); empty cells shown, as in game.
        const int perRow = 5;
        const float cell = 112;
        PanelTitle(area, I18n.T("Build Menu"), null, false, x0, 0, 10 + cell * perRow);
        var count = Math.Min(15, unit.BuildMenu.Count);
        var rows = Math.Max(2, (count + perRow - 1) / perRow);
        PanelBg(area, x0, 50, 10 + cell * perRow, 10 + cell * rows);
        // Item i has slot key i; a faction menu draws its items by DisplayOrder (CatalogUpgrade.Order), as the game does.
        var drawn = UnitCatalog.DrawOrder(unit.BuildMenu.Take(count).ToList());
        _testBuildCells.Clear();
        for (var c = 0; c < perRow * rows; c++)
        {
            float x = x0 + 10 + cell * (c % perRow), y = 60 + cell * (c / perRow);
            if (c >= count) { HudBox(area, "Empty", "SM_HUD_INFO_SKILLS_INSET_FRAME", Color.white, x, y, cell - 10, cell - 10); continue; }
            var i = drawn[c];
            var b = unit.BuildMenu[i];
            var cb = UnitCatalog.Get(b.Id);
            var own = MenuKey(p, unit.Faction, b.Id);
            var (k, km) = own.Valid ? (own.ToShortString(), true) : i < 10 ? ActionKey(p, $"InGameCommandsBuilding/Building_Slot_{i}") : ("", false);
            var sel = "build:" + i;
            _testBuildCells.Add($"{b.Id}={k}");
            HudSlot(area, "Structure", cb?.Portrait ?? b.Icon, k, km, 1f, x, y, cell - 10, cell - 10,
                () => { _slot = sel; Refresh(); }, cb?.Name ?? b.Name, sel);
        }
    }

    /// <summary>Test-only: the build menu's cells as drawn, left to right and row by row ("structure=key").</summary>
    private static readonly List<string> _testBuildCells = new();

    private const string BuildMenuPrefix = "buildmenu:";

    private static void BuildMenuRow(Transform parent, string portrait, bool on, Action pick)
    {
        var b = Button(parent, "", pick, 280, 40, on ? Hex("241E12", 0.92f) : Clear);
        var r = b.GetComponent<RectTransform>();
        if (on) { Hairline(r, new Color(Gold.r, Gold.g, Gold.b, 0.50f), 1f); LeftAccent(r, Gold, 3f); }
        var s = Icon(portrait);
        if (s != null)
        {
            var img = Box(r, "Portrait", Color.white, s);
            img.GetComponent<Image>().preserveAspect = true;
            Place(img, new Vector2(0, 0.5f), new Vector2(0, 0.5f), new Vector2(6, -17), new Vector2(40, 17));
        }
        var l = Label(r, I18n.T("Build Menu"), 15, on ? GoldLight : Text, TextAlignmentOptions.Left);
        Place(l.rectTransform, Vector2.zero, Vector2.one, new Vector2(48, 0), new Vector2(-4, 0));
    }

    /// <summary>A faction's build menu on its own page (not every faction has a builder unit).</summary>
    private static void FactionBuildMenuPage(string faction, Profile p)
    {
        var centre = Box(_body, "Centre", Clear);
        Place(centre, new Vector2(0, 0), new Vector2(0, 1), new Vector2(316, 0), new Vector2(316 + 800 * S, 0));
        var t = Label(centre, $"{FactionTitle(faction)}: {I18n.T("Build Menu")}", 22, Text, TextAlignmentOptions.Left);
        Place(t.rectTransform, new Vector2(0, 1), new Vector2(1, 1), new Vector2(16, -36), Vector2.zero);
        var area = Box(centre, "BuildMenu", Clear);
        Place(area, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(0, -44));
        var menu = new CatalogUnit { Id = BuildMenuPrefix + faction, Faction = faction, BuildMenu = UnitCatalog.FactionBuildMenu(faction) };
        if (menu.BuildMenu.Count == 0)
        {
            Note(area, "The game data has no build menu for this faction. Its keys are the same as every faction's:", 0, 0, 800, 30);
            menu.BuildMenu = Enumerable.Range(0, 10).Select(i => new CatalogUpgrade { Id = $"slot{i}", Name = $"Slot {i + 1}" }).ToList();
            var shifted = Box(area, "Slots", Clear);
            Place(shifted, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(0, -32));
            ComputeBuildMenuConflicts(menu.BuildMenu, p);
            BuildMenuPanel(shifted, menu, p, 0, 800);
        }
        else
        {
            ComputeBuildMenuConflicts(menu.BuildMenu, p);
            BuildMenuPanel(area, menu, p, 0, 800);
        }
        var right = PanelBox(_body, "Inspector");
        Place(right, new Vector2(1, 0), new Vector2(1, 1), new Vector2(-InspW, 0), Vector2.zero);
        var col = Scroll(right, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, "inspector:" + _unit + "/" + _slot);
        _tipBox = null;
        _panelRows.Clear(); _panelBoxes.Clear(); _keyBoxRects.Clear();
        if (_slot == null || !BuildSlotInspector(col, menu, p)) { ConflictBox(col); Label(col, "Click a slot of the build menu.", 18, Dim, TextAlignmentOptions.Left, 40); }
        else { SlotTooltip(col, menu, p); CloseTipBox(); }
    }

    // ---------- key conflicts on the shown card ----------

    private static readonly HashSet<string> _badKeys = new();
    private static readonly List<(string text, string id)> _cardConflicts = new();

    /// <summary>The key of a game action ("Map/Action"): the mod's when the profile sets one, else the game's.</summary>
    private static readonly Dictionary<string, Chord> _actionChords = new();

    private static Chord ActionChord(Profile p, string path)
    {
        if (!p.Disabled && p.GameActionKeys.TryGetValue(path, out var v) && !string.IsNullOrWhiteSpace(v))
            return v == GameActions.None ? default : Chord.Parse(v);
        if (_actionChords.TryGetValue(path, out var cached)) return cached;
        var found = GameActionChord(path);
        if (!found.Valid && GameKeyText(p, path) is { } gt && !string.IsNullOrWhiteSpace(gt))
            found = Chord.Parse(gt.Split(" / ")[0].Trim());
        _actionChords[path] = found;
        return found;
    }

    private static Chord GameActionChord(string path)
    {
        try
        {
            foreach (var asset in Bindings.InputAssets())
            {
                var a = asset?.FindAction(path, false);
                if (a == null) continue;
                var ch = Bindings.ReadChords(a);
                if (ch.Count > 0) return ch[0];
            }
        }
        catch { /* none */ }
        return default;
    }

    /// <summary>Which keys of the shown card are used twice in the same input map, or also by a global hotkey
    /// (the game's or the mod's). InGameCommands and InGameCommandsWargear are separate maps: a shared key
    /// there is not a conflict.</summary>
    private static void ComputeConflicts(CatalogUnit unit, List<Entry> entries, Profile p)
    {
        var items = new List<(string id, string name, Chord key, string where, string map)>();
        foreach (var e in entries.Where(x => !x.Passive))
            items.Add((e.Slot, e.Name ?? e.OrderId, Resolve(p, e).key, null, "InGameCommands"));
        if (!unit.IsBuilding)
        {
            for (var i = 0; i < Commands.Length; i++)
            {
                var c = CommandEntry(i);
                items.Add((c.Slot, c.Name, CommandKey(c, p).Item1, null, "InGameCommands"));
            }
            var grid = WargearMenuGrid(unit);
            var counts = grid.GroupBy(g => g.up.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < Math.Min(10, grid.Count); i++)
            {
                var up = grid[i].up;
                var id = "opt:" + up.Id + (counts[up.Id] > 1 ? "@" + i : "");
                items.Add((id, up.Name, ActionChord(p, $"InGameCommandsWargear/Wargear_Slot_{i}"), "wargear menu", "InGameCommandsWargear"));
            }
        }
        if (unit.IsBuilding)
        {
            for (var i = 0; i < Math.Min(10, unit.Production.Count); i++)
            {
                var own = ProdOverride(p, unit.Id, unit.Production[i]);
                items.Add(("prod:" + i, unit.Production[i].Ids != null ? unit.Production[i].Name : UnitCatalog.Get(unit.Production[i].Id)?.Name ?? unit.Production[i].Name,
                    own.Valid ? own : ActionChord(p, $"InGameStructureCommands/Structure_Slot_{i}"), "production", "InGameStructureCommands"));
            }
            var research = unit.Upgrades.Where(x => x.IsResearch).ToList();
            for (var i = 0; i < Math.Min(5, research.Count); i++)
                items.Add(("res:" + i, research[i].Name, ActionChord(p, $"InGameStructureCommands/Structure_Research_{i}"), "research", "InGameStructureCommands"));
        }
        // A builder's build menu keys work while its card is up (build menu open): they clash with the card's.
        if (unit.BuildMenu.Count > 0)
            for (var i = 0; i < Math.Min(10, unit.BuildMenu.Count); i++)
            {
                var own = MenuKey(p, unit.Faction, unit.BuildMenu[i].Id);
                items.Add(("build:" + i, UnitCatalog.Get(unit.BuildMenu[i].Id)?.Name ?? unit.BuildMenu[i].Name,
                    own.Valid ? own : ActionChord(p, $"InGameCommandsBuilding/Building_Slot_{i}"), "build menu", "InGameCommandsBuilding"));
            }
        Report(items, p);
    }

    /// <summary>The key of one item of a faction's build menu (stored as a unit override of "buildmenu:Faction").</summary>
    private static Chord MenuKey(Profile p, string faction, string structure) => UnitKey(p, BuildMenuKeys.Prefix + faction, structure);

    private static void ComputeBuildMenuConflicts(List<CatalogUpgrade> menu, Profile p)
    {
        var items = new List<(string id, string name, Chord key, string where, string map)>();
        for (var i = 0; i < Math.Min(10, menu.Count); i++)
        {
            var own = MenuKey(p, UnitCatalog.Get(menu[i].Id)?.Faction ?? "", menu[i].Id);
            items.Add(("build:" + i, UnitCatalog.Get(menu[i].Id)?.Name ?? menu[i].Name, own.Valid ? own : ActionChord(p, $"InGameCommandsBuilding/Building_Slot_{i}"), null, "InGameCommandsBuilding"));
        }
        Report(items, p);
    }

    private static void Report(List<(string id, string name, Chord key, string where, string map)> items, Profile p)
    {
        foreach (var g in items.Where(x => x.key.Valid).GroupBy(x => (x.map, x.key)))
        {
            var key = g.Key.key;
            var names = g.Select(x => x.where == null ? I18n.T(x.name) : $"{I18n.T(x.name)} ({I18n.T(x.where)})").ToList();
            var globals = new List<string>();
            if (Bindings.GlobalByChord.TryGetValue(key, out var gl)) globals.AddRange(gl.Select(n => n.Substring(n.IndexOf('/') + 1)));
            // A stance button of the card is the mod's stance hotkey itself: not a clash with itself.
            var self = g.Where(x => x.id.StartsWith("cmd:") && int.TryParse(x.id.Substring(4), out var ci) && ci < StanceCommands.Length)
                        .Select(x => StanceCommands[int.Parse(x.id.Substring(4))]).ToHashSet();
            globals.AddRange(GlobalHotkeys.On(key).Where(n => !self.Contains(n)).Select(n => I18n.T(GlobalHotkeys.Label(n))));
            if (names.Count < 2 && globals.Count == 0) continue;
            foreach (var x in g) _badKeys.Add(x.id);
            _cardConflicts.Add(($"<color=#FF5533><b>{key.ToLabel()}</b></color>   {string.Join("  ·  ", names.Concat(globals))}", g.First().id));
        }
    }

    private static void ConflictBox(Transform col)
    {
        if (_cardConflicts.Count == 0) return;
        foreach (var (text, id) in _cardConflicts.Take(8))
        {
            var b = Button(col, $"<color=#FF8E7B><size=12><b>KEY CONFLICT</b></size></color>   {text}", () => { _slot = id; Refresh(); }, 396, 34, BadBg);
            var rt = b.GetComponent<RectTransform>();
            Hairline(rt, BadLine, 1f);
            LeftAccent(rt, Bad, 3f);
            var l = b.GetComponentInChildren<TextMeshProUGUI>();
            l.alignment = TextAlignmentOptions.Left; l.fontSize = 14; l.enableWordWrapping = false; Clip(l);
            Place(l.rectTransform, Vector2.zero, Vector2.one, new Vector2(14, 0), new Vector2(-88, 0));
            var go = Label(b.transform, _slot == id ? "selected" : "Go to ›", 13, GoldLight, TextAlignmentOptions.Right);
            go.raycastTarget = false;
            Place(go.rectTransform, Vector2.zero, Vector2.one, new Vector2(0, 0), new Vector2(-12, 0));
        }
    }

    /// <summary>Remove the n-th item of the expanded plan ("upg*3" counts three).</summary>
    private static void RemovePlanItem(Profile p, string unit, int n)
    {
        unit = UnitCatalog.PlanKey(unit);
        if (!p.Plans(_plan).TryGetValue(unit, out var l) || l == null) return;
        var flat = p.PlanFor(unit, _plan);
        if (n < 0 || n >= flat.Count) return;
        flat.RemoveAt(n);
        p.Plans(_plan)[unit] = flat;
    }

    /// <summary>"AdeptusMechanicus" -> "Adeptus Mechanicus".</summary>
    private static string Pretty(string faction) =>
        System.Text.RegularExpressions.Regex.Replace(faction ?? "", "(?<=[a-z])([A-Z])", " $1");

    private static (Chord key, Tier tier) Resolve(Profile p, Entry e)
    {
        if (!p.Disabled)
        {
            var (text, tier) = p.ExplicitKey(_unit, e.OrderId);
            if (text != null) return (Chord.Parse(text), tier);
        }
        if (e.Slot.StartsWith("Structure_")) return (ActionChord(p, StructurePath(e.Slot)), Tier.Slot); // the Structure Hotkeys
        if (!p.Disabled && p.GenericUnitLayout.TryGetValue(e.Slot, out var g) && !string.IsNullOrWhiteSpace(g)) return (Chord.Parse(g), Tier.Slot);
        return (GameKey(e), Tier.Slot);
    }

    private static (Chord, Tier) CommandKey(Entry e, Profile p)
    {
        if (e.Command != null && ModCommands.TryGetValue(e.Command, out var mc))
            return (p.UnfairOff ? default : Chord.Parse(mc.get(p)), Tier.Slot);
        if (!p.Disabled && !string.IsNullOrEmpty(e.Command) && p.GameActionKeys.TryGetValue(e.Command, out var k) && !string.IsNullOrWhiteSpace(k)) return (Chord.Parse(k), Tier.Slot);
        var (_, game) = Bindings.CommandAnywhere(e.Command?.Substring(e.Command.IndexOf('/') + 1) ?? "-");
        return (game, Tier.Slot);
    }

    private static Chord GameKey(Entry e) => Bindings.SlotChordAnywhere(e.Slot);

    private static string StructurePath(string slot) => "InGameStructureCommands/" + slot;

    /// <summary>A building slot's name by its place: "Order slot 2" for Structure_Order_Slot_1.</summary>
    private static string StructureSlotName(string slot)
    {
        var us = slot.LastIndexOf('_');
        if (us < 0 || !int.TryParse(slot.Substring(us + 1), out var i)) return slot;
        var family = slot.Substring(0, us) switch
        {
            "Structure_Order_Slot" => "Order slot",
            "Structure_Skill" => "Upgrade place",
            "Structure_Research" => "Research slot",
            "Structure_Slot" => "Slot",
            _ => null,
        };
        return family == null ? slot : $"{family} {i + 1}";
    }

    // ---------- inspector ----------

    private static void InspectorHead(Transform col, Entry e, string where)
    {
        var head = Row(col, 64);
        _panelRows.Add(("Title", head.GetComponent<RectTransform>(), true));
        var cell = Box(head, "Icon", Color.white, HudSprite("SM_HUD_BUTTON _SLOT"));
        var cle = cell.gameObject.AddComponent<LayoutElement>(); cle.preferredWidth = 60; cle.preferredHeight = 60;
        var s = Icon(e.Icon, e.Icon2);
        if (s != null)
        {
            var ic = Box(cell, "I", Color.white, s);
            ic.GetComponent<Image>().preserveAspect = true;
            Place(ic, Vector2.zero, Vector2.one, new Vector2(5, 5), new Vector2(-5, -5));
        }
        Label(head, $"<size=12><color=#A6A6A6>{where}</color></size>\n{e.Name ?? e.OrderId}", 22, GoldLight, TextAlignmentOptions.Left, 64, 600);
    }

    /// <summary>The tooltip box at the end of the panel, as the game draws one: dark box, gold section titles.
    /// The tooltips of the shown item go in it (TooltipSection); dropped when nothing does.</summary>
    private static Transform _tipBox;

    private static Transform TipBox(Transform col)
    {
        var go = new GameObject("GameTooltip", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(col, false);
        go.AddComponent<Image>().color = new Color(0.04f, 0.04f, 0.04f, 0.96f);
        var v = go.AddComponent<VerticalLayoutGroup>();
        v.padding = new RectOffset { left = 12, right = 12, top = 8, bottom = 10 };
        v.spacing = 2; v.childForceExpandWidth = true; v.childForceExpandHeight = false;
        v.childControlWidth = true; v.childControlHeight = true;
        _panelRows.Add(("Tooltip", go.GetComponent<RectTransform>(), true));
        return go.transform;
    }

    /// <summary>Drop the tooltip box when no tooltip went in it.</summary>
    private static void CloseTipBox()
    {
        if (_tipBox != null && _tipBox.childCount == 0)
        {
            _tipBox.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(_tipBox.gameObject);
        }
        _tipBox = null;
    }

    private static void Section(Transform col, string text) => Label(col, text, 15, Text, TextAlignmentOptions.Left, 24);

    // ---------- the panel: the same rows for every slot, greyed when they don't apply ----------

    /// <summary>A key box: what it sets (title), the key (gold: set in the mod; grey: inherited), the Backspace hint.
    /// No click: greyed (this slot has no such key).</summary>
    private sealed class KeyBox
    {
        public string Title, Shown;
        public Action Click;
        /// <summary>Shown but not the key in use (the other box's key wins).</summary>
        public bool Overridden;
    }

    /// <summary>A row of choices; null in the panel: greyed.</summary>
    private sealed class Seg
    {
        public string Note;
        public int Current = -1;
        public Action<int> Pick;
    }

    /// <summary>The panel: left key box, this unit or building only; right key box, every unit (or building) with
    /// this slot. The left one wins when set.</summary>
    private sealed class PanelSpec
    {
        public KeyBox Left, Right;
        public Seg Cast, Auto, Multi;
        public string ResetText; public Action Reset;
        /// <summary>Anything only this slot has (more ability keys, a warning), after the fixed rows.</summary>
        public Action<Transform> Extra;
    }

    /// <summary>The panel's fixed rows, top to bottom, with whether they apply (for tests: same rows, same place).</summary>
    private static readonly List<(string name, RectTransform rt, bool on)> _panelRows = new();
    private static RectTransform _panelCol;

    private const float KeyW = 312;
    private static readonly Color Off = Hex("181818");
    private static readonly string[] CastOpts = { "Default", "Quick-cast", "Click to confirm" }, AutoOpts = { "Default", "On", "Off" },
        MultiOpts = { "Default", "All units", "Closest unit" };

    private static void DrawPanel(Transform col, PanelSpec m)
    {
        if (Engine.Profile.Disabled)
        {
            if (m.Left != null) m.Left.Click = null;
            if (m.Right != null) m.Right.Click = null;
            m.Reset = null;
        }
        _panelCol = col.GetComponent<RectTransform>();
        Section(col, "Hotkeys");
        var keys = Row(col, 72);
        _panelRows.Add(("Hotkeys", keys.GetComponent<RectTransform>(), m.Left?.Click != null || m.Right?.Click != null));
        DrawKeyBox(keys, m.Left);
        DrawKeyBox(keys, m.Right);
        DrawSeg(col, "Cast mode", CastOpts, m.Cast, "Normal waits for a click to confirm targeted abilities; Quick casts immediately at the cursor on keypress.");
        DrawSeg(col, "Auto-cast at spawn", AutoOpts, m.Auto, "Automatically turns auto-cast on for this ability when the squad spawns.");
        DrawSeg(col, "Ability multicast", MultiOpts, m.Multi, "When multiple squads are selected: Off uses default game behavior, Closest casts with the squad nearest the cursor, All casts with every selected squad.");
        var buttons = Row(col, 34);
        _panelRows.Add(("Reset", buttons.GetComponent<RectTransform>(), m.Reset != null));
        var rb = Button(buttons, m.ResetText ?? "Reset", () => m.Reset?.Invoke(), KeyW, 32, m.Reset != null ? Panel2 : Off);
        Fill(rb); // every row of the panel spans its full width: the key boxes, the choices and Reset line up
        if (m.Reset == null) rb.GetComponentInChildren<TextMeshProUGUI>().color = Dim;
        _panelBoxes.Add(m.Reset != null ? "[reset on]" : "[reset off]");
        m.Extra?.Invoke(col);
        if (_sideCol == null) ConflictBox(col); // on a unit's page it heads the right column
        _tipBox = TipBox(_sideCol ?? col);
    }

    private static readonly List<string> _panelBoxes = new();

    /// <summary>A button that takes its share of the row's free width (equal shares for equal preferred widths).</summary>
    private static void Fill(Button b) => b.GetComponent<LayoutElement>().flexibleWidth = 1;

    private static void DrawKeyBox(Transform row, KeyBox k)
    {
        var on = k?.Click != null;
        _panelBoxes.Add($"[{k?.Title}{(on ? "" : " off")}{(k?.Overridden == true ? " overridden" : "")}]");
        var shown = k?.Overridden == true ? $"<color=#6A6A6A><s>{StripColor(k.Shown)}</s></color>" : k?.Shown;
        var offShown = string.IsNullOrEmpty(k?.Shown) ? "—" : StripColor(k.Shown);
        var text = on
            ? $"<size=11><color=#A6A6A6>{k.Title}</color></size>\n<size=26>{shown}</size>"
            : $"<size=11><color=#5C636B>{k?.Title ?? ""}</color></size>\n<size=26><color=#5C636B>{offShown}</color></size>";
        var kb = Button(row, text, () => k?.Click?.Invoke(), KeyW, 72, on ? Bg : Off);
        Fill(kb);
        if (on) _keyBoxRects.Add(kb.GetComponent<RectTransform>());
    }

    // The clickable key boxes of the panel shown, in drawing order (left, right), for tests.
    private static readonly List<RectTransform> _keyBoxRects = new();

    private static string StripColor(string s) => System.Text.RegularExpressions.Regex.Replace(s ?? "", "</?color[^>]*>", "");

    /// <summary>A row of 2-3 choices; the current one gold. Null or Pick == null: greyed, nothing current.</summary>
    private static void DrawSeg(Transform col, string label, string[] options, Seg s, string tip = null)
    {
        var active = s != null && s.Pick != null;
        // One line: the setting's name (what it is now under it), then its choices.
        var row = Row(col, 38);
        row.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.MiddleLeft;
        HoverTip(row.GetComponent<RectTransform>(), tip);
        _panelRows.Add((label, row.GetComponent<RectTransform>(), active));
        var note = string.IsNullOrEmpty(s?.Note) ? "" : $"\n<size=12><color=#{(active ? "A6A6A6" : "625E57")}>{s.Note}</color></size>";
        Label(row, I18n.T(label) + note, 15, active ? Text : Dim, TextAlignmentOptions.Left, 38, 200).enableWordWrapping = false;
        for (var i = 0; i < options.Length; i++)
        {
            var k = i;
            var b = Button(row, options[i], () => s?.Pick?.Invoke(k), 120, 30, !active ? Off : i == s.Current ? Gold : Panel2);
            Fill(b);
            if (!active) b.GetComponentInChildren<TextMeshProUGUI>().color = Dim;
        }
    }

    /// <summary>For tests: the rows of the shown panel and their place, after layout ("Hotkeys@-90 on").</summary>
    private static string PanelRowsText()
    {
        if (_panelRows.Count == 0 || _panelCol == null || _panelCol.WasCollected) return "none";
        var boxes = "boxes " + string.Join(" ", _panelBoxes) + ", ";
        try
        {
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(_panelCol);
            var top = _panelRows[0].rt.anchoredPosition.y;
            return boxes + string.Join(", ", _panelRows.Where(r => r.rt != null && !r.rt.WasCollected)
                .Select(r => $"{r.name}@{Mathf.RoundToInt(top - r.rt.anchoredPosition.y)}{(r.on ? "" : " off")}"));
        }
        catch (Exception e) { return "error " + e.Message; }
    }

    private static string KeyText(Chord c, bool mine) =>
        c.Valid ? (mine ? $"<color=#F0CA6A>{c.ToLabel()}</color>" : c.ToLabel()) : "<color=#A6A6A6>Unbound</color>";

    private static Chord GameChord(string path)
    {
        if (_actionChords.TryGetValue(path, out var c)) return c;
        return _actionChords[path] = GameActionChord(path);
    }

    /// <summary>A game action's key box (every unit or building): click to capture, Backspace for no key.</summary>
    private static KeyBox ActionBox(Profile p, string title, string label, string path) => new()
    {
        Title = title, Shown = KeyText(ActionChord(p, path), !p.Disabled && p.GameActionKeys.ContainsKey(path)),
        Click = p.Disabled ? null : () => CaptureActionKey(label, path),
    };

    private static void ResetAction(PanelSpec m, Profile p, string path)
    {
        m.ResetText = "Reset to the game's key";
        // A saved key that is the game's own changes nothing: no Reset for it.
        if (!p.Disabled && p.GameActionKeys.TryGetValue(path, out var v) && !IsGameKey(p, path, v)) m.Reset = () => Edit(pp => pp.GameActionKeys.Remove(path));
    }

    /// <summary>The game's own key(s) for an action ("U", "Ctrl+A", "A / B"), read with the mod's rebinds taken out
    /// (GameKeys), else the profile's snapshot of them; null when unknown.</summary>
    private static string GameKeyText(Profile p, string path)
    {
        var k = GameKeys.All()?.FirstOrDefault(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
        if (k != null && !k.CompositeOnly) return k.Keys;
        return p.GameKeys.TryGetValue(path, out var s) && s != "(composite)" ? s : null;
    }

    /// <summary>This key text is the game's own key for the action (so storing it as an override changes nothing).</summary>
    private static bool IsGameKey(Profile p, string path, string text)
    {
        if (string.IsNullOrWhiteSpace(text) || text == GameActions.None) return false;
        var game = GameKeyText(p, path);
        if (string.IsNullOrEmpty(game)) return false;
        var c = Chord.Parse(text);
        return game.Split(" / ").Any(g => string.Equals(g.Trim(), text.Trim(), StringComparison.OrdinalIgnoreCase) ||
                                          c.Valid && Chord.Parse(g.Trim()).Equals(c));
    }

    /// <summary>Saves a game action's key: the game's own key removes the override instead (nothing to reset);
    /// empty means no key.</summary>
    private static void SetGameKey(Profile pp, string path, string text)
    {
        if (IsGameKey(pp, path, text)) pp.GameActionKeys.Remove(path);
        else pp.GameActionKeys[path] = string.IsNullOrEmpty(text) ? GameActions.None : text;
    }

    /// <summary>A unit override's key (this unit only). Unset: the slot's key, dimmed.</summary>
    private static Chord UnitKey(Profile p, string unit, string id) =>
        p.Disabled ? default
        : p.Units.TryGetValue(UnitCatalog.PlanKey(unit), out var u) && u != null && u.TryGetValue(id, out var s) && s?.Key != null ? Chord.Parse(s.Key)
            : p.SharedUpgradeKey(unit, id) is { } shared ? Chord.Parse(shared) : default;

    private static void SetUnitKey(Profile pp, string unit, string id, Chord c)
    {
        unit = UnitCatalog.PlanKey(unit);
        // A shared building's upgrade: the key replaces the one set under another faction's version of it.
        if (pp.Units.TryGetValue(unit, out var all) && all != null)
            foreach (var other in all.Keys.Where(k => !string.Equals(k, id, StringComparison.OrdinalIgnoreCase) && Profile.SameSharedUpgrade(unit, k, id)).ToList())
                if (all[other] is { } o) { o.Key = null; if (Empty(o)) all.Remove(other); }
        if (c.Valid)
        {
            if (!pp.Units.TryGetValue(unit, out var u) || u == null) pp.Units[unit] = u = new();
            if (!u.TryGetValue(id, out var st) || st == null) u[id] = st = new();
            st.Key = c.ToProfileString();
        }
        else if (pp.Units.TryGetValue(unit, out var u) && u != null && u.TryGetValue(id, out var st) && st != null)
        {
            st.Key = null;
            if (Empty(st)) u.Remove(id);
            if (u.Count == 0) pp.Units.Remove(unit);
        }
    }

    /// <summary>A card slot's key on every unit (the generic layout, first read from the game's Controls menu).</summary>
    private static KeyBox SlotBox(Profile p, string slot, bool overridden)
    {
        // A building's slot is a game action of the Structure Hotkeys: the same setting as its row in the Global tab.
        // Named by the slot, not the action: the game's name (Demolish, Set Rally Point) is what most buildings put
        // there, but a Sentry Pylon's first order slot is its Teleportation Matrix.
        if (slot.StartsWith("Structure_"))
        {
            var path = StructurePath(slot);
            var name = StructureSlotName(slot);
            var box = ActionBox(p, $"{name} · every building", $"{name} (every building)", path);
            box.Overridden = overridden;
            return box;
        }
        string g = null;
        var mine = !p.Disabled && p.GenericUnitLayout.TryGetValue(slot, out g) && !string.IsNullOrWhiteSpace(g);
        var generic = mine ? Chord.Parse(g) : Bindings.SlotChordAnywhere(slot);
        return new KeyBox
        {
            Title = $"{slot} · every unit", Shown = KeyText(generic, mine), Overridden = !p.Disabled && overridden,
            Click = p.Disabled ? null : () => StartCapture($"Key for {slot} (every unit's card)", false,
                (c, _) => Edit(pp => { if (c.Valid) pp.GenericUnitLayout[slot] = c.ToProfileString(); else pp.GenericUnitLayout.Remove(slot); })),
        };
    }

    /// <summary>The card slot each planned upgrade's first ability lands in (null: no ability), as PlannedAbilityKeys
    /// counts them: from the first option slot, in plan order, research left out.</summary>
    private static string PlannedSlot(CatalogUnit unit, List<string> plan, int i)
    {
        var next = unit.FirstOptionSlot;
        for (var j = 0; j < plan.Count; j++)
        {
            if (UnitCatalog.IsResearch(plan[j])) continue;
            var up = unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, plan[j], StringComparison.OrdinalIgnoreCase));
            if (up == null || up.Abilities.Count == 0) { if (j == i) return null; continue; }
            if (j == i) return $"Order_Slot_{next}";
            next += up.Abilities.Count;
        }
        return null;
    }

    /// <summary>The key box of an ability an upgrade gives, for this unit only (none for a passive ability).</summary>
    private static KeyBox AbilityBox(CatalogButton a, CatalogUnit unit, Profile p)
    {
        var id = a.OrderId;
        if (UnitCatalog.IsPassive(id)) return new KeyBox { Title = $"{a.Name ?? id} · passive" };
        var key = UnitKey(p, unit.Id, id);
        return new KeyBox
        {
            Title = $"{a.Name ?? id} · {unit.Name} only", Shown = key.Valid ? $"<color=#F0CA6A>{key.ToLabel()}</color>" : "<color=#6A6A6A>—</color>",
            Click = () => StartCapture($"Key for {a.Name ?? id} ({unit.Name})", false, (c, _) => Edit(pp => SetUnitKey(pp, unit.Id, id, c))),
        };
    }

    /// <summary>An ability's cast mode, auto-cast (when it can) and multicast rows, for the shown unit.</summary>
    private static void AbilitySegs(PanelSpec m, Profile p, string orderId, bool canAuto)
    {
        if (p.UnfairOff)
        {
            m.Cast = new Seg();
            if (canAuto) m.Auto = new Seg();
            m.Multi = new Seg();
            return;
        }
        var s = Settings(p, orderId, false);
        m.Cast = new Seg
        {
            Note = $"{I18n.T("now")} {I18n.T(p.QuickCastFor(_unit, orderId) ? "quick-cast" : "click to confirm")}", Current = s?.QuickCast == null ? 0 : s.QuickCast.Value ? 1 : 2,
            Pick = k => Edit(pp => Settings(pp, orderId, true).QuickCast = k == 0 ? (bool?)null : k == 1),
        };
        if (canAuto)
            m.Auto = new Seg
            {
                Note = $"{I18n.T("now")} {I18n.T(p.AutoCastDefault(_unit, orderId) ? "on" : "off")}", Current = s?.AutoCastByDefault == null ? 0 : s.AutoCastByDefault.Value ? 1 : 2,
                Pick = k => Edit(pp => Settings(pp, orderId, true).AutoCastByDefault = k == 0 ? (bool?)null : k == 1),
            };
        m.Multi = new Seg
        {
            Note = $"{I18n.T("now")} {I18n.T(MulticastName(p.SeveralUnitsFor(_unit, orderId)))}",
            Current = Profile.ParseMode(s?.SeveralUnits) switch { SeveralUnitsMode.All => 1, SeveralUnitsMode.Closest => 2, _ => 0 },
            Pick = k => Edit(pp => Settings(pp, orderId, true).SeveralUnits = k switch { 1 => "All", 2 => "Closest", _ => null }),
        };
    }

    private static void BuildInspector(Transform col, Entry e, Profile p)
    {
        var orderId = e.OrderId;
        var shown = UnitCatalog.Get(_unit);
        InspectorHead(col, e, e.Slot.StartsWith("Order_Slot") && SlotIndex(e.Slot) >= 5 ? $"Skills & upgrades · {e.Slot}" : $"Orders · {e.Slot}");
        var m = new PanelSpec();
        if (e.Passive)
        {
            // A weapon or a passive ability: the game keeps its card slot and shows no key.
            m.Left = new KeyBox { Title = e.IsAbility ? "Passive ability · no key" : "Weapon · no key" };
            m.Right = new KeyBox { Title = $"Slot · every unit" };
            DrawPanel(col, m);
            return;
        }
        var s = Settings(p, orderId, false);
        var own = UnitKey(p, _unit, orderId);
        p.GenericUnitLayout.TryGetValue(e.Slot, out var g);
        var generic = string.IsNullOrWhiteSpace(g) ? GameKey(e) : Chord.Parse(g);
        var slot = e.Slot;
        m.Left = new KeyBox
        {
            Title = $"{shown?.Name ?? _unit} only", Shown = own.Valid ? $"<color=#F0CA6A>{own.ToLabel()}</color>" : "<color=#6A6A6A>—</color>",
            Click = () => StartCapture($"Key for {e.Name ?? orderId} ({shown?.Name ?? _unit} only)", false, (c, _) => Edit(pp => SetUnitKey(pp, _unit, orderId, c))),
        };
        m.Right = SlotBox(p, slot, own.Valid);
        if (e.IsAbility) AbilitySegs(m, p, orderId, e.CanAutoCast);
        m.ResetText = "Reset to the slot's key";
        if (own.Valid) m.Reset = () => Edit(pp => SetUnitKey(pp, _unit, orderId, default));
        else if (slot.StartsWith("Structure_")) ResetAction(m, p, StructurePath(slot));
        DrawPanel(col, m);
    }

    /// <summary>The key a building gives one of its production units (a unit override keyed by the building).</summary>
    private static Chord ProdOverride(Profile p, string building, CatalogUpgrade unit)
    {
        if (!p.Units.TryGetValue(building, out var u) || u == null) return default;
        foreach (var id in unit.AllIds) // the Character slot: whichever character has a key
            if (u.TryGetValue(id, out var s) && s?.Key != null) return Chord.Parse(s.Key);
        return default;
    }

    /// <summary>A production slot's key at this building: its own, else the slot's key (every building).</summary>
    private static (string text, bool mine) ProdKey(Profile p, CatalogUnit building, int i)
    {
        var own = ProdOverride(p, building.Id, building.Production[i]);
        if (own.Valid) return (own.ToShortString(), true);
        return i < 10 ? ActionKey(p, $"InGameStructureCommands/Structure_Slot_{i}") : ("", false);
    }

    private static void Head(Transform col, string icon, string name, string where) =>
        InspectorHead(col, new Entry { Icon = icon, Name = name }, where);

    /// <summary>The right panel for a slot that isn't a card button: production, research, build menu, a wargear
    /// option or a planned upgrade. False when the slot id isn't one of those (or is out of range).</summary>
    private static bool BuildSlotInspector(Transform col, CatalogUnit unit, Profile p)
    {
        var colon = _slot?.IndexOf(':') ?? -1;
        if (colon <= 0) return false;
        var kind = _slot.Substring(0, colon);
        var arg = _slot.Substring(colon + 1);
        var hasIndex = int.TryParse(arg, out var i) && i >= 0;
        if (kind is "prod" or "build" or "res" or "plan" && !hasIndex) return false;
        var m = new PanelSpec();
        switch (kind)
        {
            case "prod":
            {
                if (i >= unit.Production.Count) return false;
                var pu = unit.Production[i];
                var cu = UnitCatalog.Get(pu.Id);
                var name = pu.Ids != null ? pu.Name : cu?.Name ?? pu.Name;
                Head(col, cu?.Portrait, name, $"Production · slot {i + 1}");
                // This building only: a unit override keyed by the building (the mod presses the production button).
                // The Character slot sets it for every character (the HQ offers the one picked before the battle).
                var bid = unit.Id; var uids = pu.AllIds.ToList();
                var own = ProdOverride(p, bid, pu);
                var path = $"InGameStructureCommands/Structure_Slot_{i}";
                var slotKey = i < 10 ? ActionChord(p, path) : default;
                m.Left = new KeyBox
                {
                    Title = $"{unit.Name} only", Shown = own.Valid ? $"<color=#F0CA6A>{own.ToLabel()}</color>" : KeyText(slotKey, false),
                    Click = () => StartCapture($"Key for {name} at {unit.Name} only", false, (c, _) => Edit(pp => SetProdKey(pp, bid, uids, c))),
                };
                if (i < 10)
                {
                    m.Right = ActionBox(p, $"Slot {i + 1} · every building", $"Production slot {i + 1} (every building)", path);
                    m.Right.Overridden = own.Valid;
                }
                else m.Right = new KeyBox { Title = $"Slot {i + 1} · the game has no key" };
                m.ResetText = "Reset to the slot's key";
                if (own.Valid) m.Reset = () => Edit(pp => SetProdKey(pp, bid, uids, default));
                break;
            }
            case "build":
            {
                if (i >= unit.BuildMenu.Count) return false;
                var b = unit.BuildMenu[i];
                var cb = UnitCatalog.Get(b.Id);
                Head(col, cb?.Portrait ?? b.Icon, cb?.Name ?? b.Name, $"Build menu · slot {i + 1}");
                var path = $"InGameCommandsBuilding/Building_Slot_{i}";
                var menuId = BuildMenuKeys.Prefix + unit.Faction; var sid = b.Id;
                var own = UnitKey(p, menuId, sid);
                var fname = FactionTitle(unit.Faction);
                m.Left = new KeyBox
                {
                    Title = $"{fname} build menu only", Shown = own.Valid ? $"<color=#F0CA6A>{own.ToLabel()}</color>" : "<color=#6A6A6A>—</color>",
                    Click = () => StartCapture($"Key for {cb?.Name ?? b.Name} ({fname} build menu only)", false, (c, _) => Edit(pp => SetUnitKey(pp, menuId, sid, c))),
                };
                if (i < 10)
                {
                    m.Right = ActionBox(p, $"Slot {i + 1} · every build menu", $"Build menu slot {i + 1} (every faction)", path);
                    m.Right.Overridden = own.Valid;
                    ResetAction(m, p, path);
                }
                else m.Right = new KeyBox { Title = $"Slot {i + 1} · the game has no key" };
                if (own.Valid) { m.ResetText = "Reset to the slot's key"; m.Reset = () => Edit(pp => SetUnitKey(pp, menuId, sid, default)); }
                break;
            }
            case "res":
            {
                var research = unit.Upgrades.Where(x => x.IsResearch).ToList();
                if (i >= research.Count) return false;
                var r = research[i];
                Head(col, r.Icon, r.Name, $"Research · {unit.Name}");
                var path = $"InGameStructureCommands/Structure_Research_{i}";
                if (i < 5)
                {
                    m.Right = ActionBox(p, $"Research slot {i + 1} · every building", $"Research slot {i + 1} (every building)", path);
                    ResetAction(m, p, path);
                }
                else m.Right = new KeyBox { Title = $"Research slot {i + 1} · the game has no key" };
                break;
            }
            case "opt":
            {
                // "opt:upgrade" (first menu button) or "opt:upgrade@slot" (that Wargear_Slot button).
                var optId = arg;
                var optIndex = -1;
                var at = arg.LastIndexOf('@');
                if (at > 0 && int.TryParse(arg.Substring(at + 1), out var mi)) { optId = arg.Substring(0, at); optIndex = mi; }
                var options = WargearOptions(unit);
                var oi = optIndex >= 0 && optIndex < options.Count &&
                         string.Equals(options[optIndex].up.Id, optId, StringComparison.OrdinalIgnoreCase)
                    ? optIndex
                    : options.FindIndex(o => string.Equals(o.up.Id, optId, StringComparison.OrdinalIgnoreCase));
                if (oi < 0) return false;
                var up = options[oi].up;
                // A chain of tiers (Sensorium I → III) is one place on the building: one key for all its tiers.
                var place = unit.IsBuilding ? UpgradePlaces(unit).FirstOrDefault(pl => pl.Any(x => x.Id == up.Id)) : null;
                var tiers = place != null && place.Count > 1 ? place.Select(x => x.Id).ToList() : new List<string> { up.Id };
                if (tiers.Count > 1) up = place[0];
                var upName = tiers.Count > 1 ? ChainName(place) : up.Name;
                Head(col, up.Icon, upName, tiers.Count > 1
                    ? $"Upgrade · {unit.Name} · one after the other, in the same place: not planned"
                    : $"{(unit.IsBuilding ? "Upgrade" : "Wargear")} · {unit.Name}");
                // Click the icon to plan it, a planned one to take it out (the panel shows what it is and its keys).
                string where, path, label;
                if (unit.IsBuilding)
                {
                    var bi = UpgradePlaces(unit).FindIndex(pl => pl.Any(x => x.Id == up.Id));
                    (where, path, label) = bi >= 0 && bi < 4
                        ? ("Upgrade place · every building", $"InGameStructureCommands/Structure_Skill_{bi}", $"Building upgrade {bi + 1} (every building)")
                        : ("Upgrade place · the game has no key", null, null);
                }
                else
                    (where, path, label) = oi < 10
                        ? ("Wargear menu · every unit", $"InGameCommandsWargear/Wargear_Slot_{oi}", $"Wargear menu option {oi + 1} (every unit)")
                        : ("Wargear menu · the game has no key", null, null);
                // The option is the upgrade: its keys buy it (the ability it gives has its own, on the card).
                var own = UnitKey(p, unit.Id, up.Id);
                var uid = unit.Id;
                m.Left = new KeyBox
                {
                    Title = $"{upName} · {unit.Name} only", Shown = own.Valid ? $"<color=#F0CA6A>{own.ToLabel()}</color>" : "<color=#6A6A6A>—</color>",
                    Click = () => StartCapture($"Key for {upName} ({unit.Name} only)", false, (c, _) => Edit(pp => { foreach (var t in tiers) SetUnitKey(pp, uid, t, c); })),
                };
                if (path != null)
                {
                    m.Right = ActionBox(p, where, label, path);
                    m.Right.Overridden = own.Valid;
                    ResetAction(m, p, path);
                }
                else m.Right = new KeyBox { Title = where };
                if (own.Valid) { m.ResetText = unit.IsBuilding ? "Reset to the place's key" : "Reset to the menu's key"; m.Reset = () => Edit(pp => { foreach (var t in tiers) SetUnitKey(pp, uid, t, default); }); }
                break;
            }
            case "plan":
            {
                var plan = p.PlanFor(unit.Id, _plan);
                if (i >= plan.Count) return false;
                var up = unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, plan[i], StringComparison.OrdinalIgnoreCase));
                Head(col, up?.Icon, up?.Name ?? plan[i], $"Upgrade plan · #{i + 1}");
                var abilities = up?.Abilities.ToList() ?? new List<CatalogButton>();
                // A planned item on the card is the ability it will give: its key for this unit, and the key of the
                // card slot it lands in (every unit).
                m.Left = abilities.Count > 0 ? AbilityBox(abilities[0], unit, p) : new KeyBox { Title = "No ability" };
                var landsIn = PlannedSlot(unit, plan, i);
                var passive = abilities.Count == 0 || UnitCatalog.IsPassive(abilities[0].OrderId);
                m.Right = landsIn != null && !passive ? SlotBox(p, landsIn, UnitKey(p, unit.Id, abilities[0].OrderId).Valid) : new KeyBox { Title = landsIn != null ? $"{landsIn} · every unit" : "Card slot · every unit" };
                if (!passive)
                {
                    AbilitySegs(m, p, abilities[0].OrderId, abilities[0].CanAutoCast);
                    var aid = abilities[0].OrderId;
                    m.ResetText = "Reset to the slot's key";
                    if (UnitKey(p, unit.Id, aid).Valid) m.Reset = () => Edit(pp => SetUnitKey(pp, unit.Id, aid, default));
                }
                var (wmine, widx, wat) = WargearPlan(unit, p);
                var w = widx.IndexOf(i);
                string warn = null;
                if (!unit.IsBuilding && w >= 0 && wat[w] < 0)
                {
                    var holder = SlotHolder(unit, wmine, wat, plan[i]);
                    var held = holder >= 0 ? unit.Upgrades.FirstOrDefault(c => string.Equals(c.Id, wmine[holder], StringComparison.OrdinalIgnoreCase))?.Name ?? wmine[holder] : null;
                    warn = held != null
                        ? $"No slot for it: it goes in the same slot as #{holder + 1} {held}, and a unit gets one upgrade per slot. The plan's key skips it. Take one of the two out."
                        : "No slot offers it: the plan's key skips it.";
                }
                m.Extra = c =>
                {
                    for (var a = 1; a < abilities.Count; a++) DrawKeyBox(Row(c, 72), AbilityBox(abilities[a], unit, p));
                    if (warn != null) Label(c, warn, 14, Bad, TextAlignmentOptions.TopLeft, 60);
                };
                break;
            }
            default: return false;
        }
        DrawPanel(col, m);
        return true;
    }

    private static void SetProdKey(Profile pp, string bid, List<string> uids, Chord c)
    {
        foreach (var uid in uids)
        {
            if (c.Valid)
            {
                if (!pp.Units.TryGetValue(bid, out var u) || u == null) pp.Units[bid] = u = new();
                if (!u.TryGetValue(uid, out var st) || st == null) u[uid] = st = new();
                st.Key = c.ToProfileString();
            }
            else if (pp.Units.TryGetValue(bid, out var u) && u != null && u.TryGetValue(uid, out var st) && st != null)
            {
                st.Key = null;
                if (Empty(st)) u.Remove(uid);
                if (u.Count == 0) pp.Units.Remove(bid);
            }
        }
    }

    /// <summary>The tooltip of the slot shown by BuildSlotInspector: the unit, structure, research or upgrade, then
    /// the abilities an upgrade gives.</summary>
    private static void SlotTooltip(Transform col, CatalogUnit unit, Profile p)
    {
        var colon = _slot?.IndexOf(':') ?? -1;
        if (colon <= 0) return;
        var kind = _slot.Substring(0, colon);
        var arg = _slot.Substring(colon + 1);
        var hasIndex = int.TryParse(arg, out var i) && i >= 0;
        if (kind is "prod" or "build" or "res" or "plan" && !hasIndex) return;
        string upId = null;
        switch (kind)
        {
            case "prod": if (i < unit.Production.Count) TooltipSection(col, "unit", unit.Production[i].Id, unit.Production[i].Name); return;
            case "build": if (i < unit.BuildMenu.Count) TooltipSection(col, "unit", unit.BuildMenu[i].Id, unit.BuildMenu[i].Name); return;
            case "res":
            {
                var research = unit.Upgrades.Where(x => x.IsResearch).ToList();
                if (i < research.Count) TooltipSection(col, "research", research[i].Id, research[i].Name);
                return;
            }
            case "opt":
            {
                var at = arg.LastIndexOf('@');
                upId = at > 0 && int.TryParse(arg.Substring(at + 1), out _) ? arg.Substring(0, at) : arg;
                break;
            }
            case "plan": { var plan = p.PlanFor(unit.Id, _plan); if (i < plan.Count) upId = plan[i]; break; }
        }
        if (upId == null) return;
        var up = unit.Upgrades.FirstOrDefault(x => string.Equals(x.Id, upId, StringComparison.OrdinalIgnoreCase));
        // The upgrade's data already covers the abilities it gives: each ability shows only what is new.
        var seen = new HashSet<string>();
        TooltipSection(col, "upgrade", upId, up?.Name, seen: seen);
        foreach (var a in up?.Abilities ?? new List<CatalogButton>()) TooltipSection(col, "ability", a.OrderId, a.Name, seen: seen);
    }

    private static readonly List<string> _shownTips = new();
    private static bool _allData;

    /// <summary>The game's tooltip text, then every value of the item's game data (what the game doesn't show too).</summary>
    /// <param name="seen">Text and data lines already shown above (an upgrade before the abilities it gives):
    /// left out here, and the whole block shrinks to its raw-data button when nothing new is left.</param>
    private static void TooltipSection(Transform col, string kind, string id, string name, bool withText = true, HashSet<string> seen = null)
    {
        var tip = Tooltips.For(kind, id);
        if (tip == null) { _shownTips.Add($"{kind} {id}: no data"); return; }
        var text = withText && !string.IsNullOrWhiteSpace(tip.Text) ? tip.Text.Trim() : null;
        if (text != null && seen != null && !seen.Add(text)) text = null;
        // A section title that only says what the item is (the upgrade's "Gives X" covers an ability's "Ability").
        var sections = tip.Stats.Select(sec => (sec.Title, Lines: sec.Lines.Where(l => seen == null || seen.Add(l)).ToList()))
            .Where(x => x.Lines.Count > 0).ToList();
        var nothingNew = seen != null && text == null && sections.Count == 0;
        _shownTips.Add($"{kind} {id}: text {(string.IsNullOrWhiteSpace(tip.Text) ? "none" : "yes")}{(nothingNew ? "; all shown above" : "")}; " +
                       string.Join("; ", sections.SelectMany(x => x.Lines.Select(l => $"{x.Title}: {l}"))) + "; " +
                       string.Join("; ", tip.Details.Select(d => $"{d.name}={d.value}")));
        if (!nothingNew)
        {
            // In the game-style box under the title when there is one; a later part (an ability the upgrade
            // gives) is titled with its name.
            var box = _tipBox ?? col;
            if (_tipBox == null) Section(col, withText ? $"Tooltip · {name ?? id}" : $"Game data · {name ?? id}");
            else if (box.childCount > 0) Label(box, $"<color=#E7D9A0>{name ?? id}</color>", 16, Text, TextAlignmentOptions.Left, 28);
            if (text != null) Label(box, text, 14, new Color(0.9f, 0.89f, 0.85f, 1), TextAlignmentOptions.TopLeft);
            foreach (var (title, lines) in sections)
            {
                Label(box, $"<color=#E1BE64>{title}</color>", 15, Text, TextAlignmentOptions.Left, 24);
                Label(box, string.Join("\n", lines), 13, new Color(0.9f, 0.89f, 0.85f, 1), TextAlignmentOptions.TopLeft);
            }
        }
        if (tip.Details.Count > 0)
        {
            var what = nothingNew ? $"the ability's game data, {name ?? id}" : "game data";
            Button(col, (_allData ? "Hide" : "Show") + $" all {what} ({tip.Details.Count} values)", () => { _allData = !_allData; Refresh(); }, 300, 28, Panel2);
            if (_allData)
                Label(col, string.Join("\n", tip.Details.Select(d => $"{d.name}: <color=#F0CA6A>{d.value}</color>")), 12, Dim, TextAlignmentOptions.TopLeft);
        }
        Label(col, $"<color=#6A6A6A>{id}</color>", 11, Dim, TextAlignmentOptions.Left, 18);
    }

    /// <summary>The abilities an upgrade gives, each with its key for every unit that has it (an ability override).</summary>
    private static void MovePlanItem(Profile p, string unit, int n, int by)
    {
        unit = UnitCatalog.PlanKey(unit);
        var flat = p.PlanFor(unit, _plan);
        var m = n + by;
        if (n < 0 || n >= flat.Count || m < 0 || m >= flat.Count) return;
        (flat[n], flat[m]) = (flat[m], flat[n]);
        p.Plans(_plan)[unit] = flat;
        _slot = "plan:" + m;
    }

    private static void BuildCommandInspector(Transform col, Entry e, Profile p)
    {
        var m = new PanelSpec();
        if (e.Command != null && ModCommands.TryGetValue(e.Command, out var mc))
        {
            InspectorHead(col, e, "Mod hotkey · every unit");
            var mk = p.UnfairOff ? default : Chord.Parse(mc.get(p));
            m.Left = new KeyBox { Title = "This unit only" };
            m.Right = new KeyBox
            {
                Title = "Mod hotkey · every unit", Shown = p.UnfairOff ? "—" : KeyText(mk, mk.Valid),
                Click = p.UnfairOff ? null : () => StartCapture($"Key for {e.Name}", false, (c, _) => Edit(pp => mc.set(pp, c.Valid ? c.ToProfileString() : ""))),
            };
            m.ResetText = "Clear";
            if (!p.UnfairOff && mk.Valid) m.Reset = () => Edit(pp => mc.set(pp, ""));
            DrawPanel(col, m);
            return;
        }
        InspectorHead(col, e, "Game command · every unit");
        m.Left = new KeyBox { Title = "This unit only" };
        if (string.IsNullOrEmpty(e.Command)) m.Right = new KeyBox { Title = "The game has no key for it" };
        else
        {
            var path = e.Command;
            m.Right = ActionBox(p, "Game command · every unit", $"{e.Name} (game command {path})", path);
            ResetAction(m, p, path);
        }
        DrawPanel(col, m);
    }

    // ---------- Global tab ----------

    /// <summary>The HUD card with no unit: the orders row, the ability slots, the stance column and attach. A slot
    /// key goes to GenericUnitLayout (every unit's card), the stances to the mod's stance keys, the combat style
    /// and attach buttons to the game's own actions.</summary>
    private static void DefaultCard(Transform parent, Profile p)
    {
        var holder = new GameObject("DefaultCard", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        holder.transform.SetParent(parent, false);
        var le = holder.AddComponent<LayoutElement>();
        le.preferredHeight = 470 * Sg; le.minHeight = 470 * Sg;
        var card = holder.GetComponent<RectTransform>();
        card.pivot = new Vector2(0, 1);
        card.localScale = new Vector3(Sg / S, Sg / S, 1);
        var grey = new Color(0.78f, 0.78f, 0.78f, 1);

        void SlotButton(string slot, string icon, string name, float x, float y, float w, float h)
        {
            string g = null;
        var mine = !p.Disabled && p.GenericUnitLayout.TryGetValue(slot, out g) && !string.IsNullOrWhiteSpace(g);
            var key = mine ? Chord.Parse(g) : Bindings.SlotChordAnywhere(slot);
            var label = name;
            HudSlot(card, slot, icon, key.Valid ? key.ToShortString() : "", mine, p.Disabled ? 0.45f : 1f, x, y, w, h,
                p.Disabled ? null : () => StartCapture($"Default key: {label} ({slot}), every unit", false,
                    (c, _) => Edit(pp => { if (c.Valid) pp.GenericUnitLayout[slot] = c.ToProfileString(); else pp.GenericUnitLayout.Remove(slot); })), name, "slot:" + slot);
        }

        // Orders row: retreat, reinforce, attack-move, halt, melee / ranged.
        HudBox(card, "ActionsBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", grey, 0, 0, 670, 140);
        string[] orderIcons = { "Icon_Order_Retreat", "Icon_Ability_UnitReinforcement", "Icon_Order_AttackMove", "Icon_Order_Halt" };
        string[] orderNames = { "Retreat", "Reinforce", "Attack move", "Halt" };
        for (var i = 0; i < 4; i++) SlotButton($"Order_Slot_{i}", orderIcons[i], orderNames[i], 10 + 130 * i, 10, 120, 120);
        var style = CommandEntry(3);
        var (sk, sm) = string.IsNullOrEmpty(style.Command) ? ("", false) : ActionKey(p, style.Command);
        HudSlot(card, "Style", style.Icon, sk, sm, p.Disabled ? 0.45f : 1f, 530, 10, 120, 120,
            p.Disabled || string.IsNullOrEmpty(style.Command) ? null : () => CaptureActionKey("Melee / ranged (every unit)", style.Command), style.Name);

        // Ability slots (the skills & upgrades row): numbered, the unit's own abilities fill them.
        HudBox(card, "TitleBg", "SM_HUD_BOX_BACKGROUND_THIN", Color.white, 0, 140, 670, 50);
        HudBox(card, "TitleFrame", "SM_HUD_INFO_SKILLS_HEADER3", new Color(0.8f, 0.8f, 0.8f, 1), 0, 140, 670, 50);
        var wt = Label(card, Loca.First("WARGEAR", "upgrade_grid_title").ToUpperInvariant(), 26, HudGold, TextAlignmentOptions.Center);
        wt.raycastTarget = false;
        At(wt.rectTransform, 60, 142, 550, 46);
        var wk = Bindings.CommandAnywhere("ToggleUpgradeMenu");
        if (wk.key.Valid) KeyBadge(card, wk.key.ToShortString(), false, 12, 147, 40, 36);
        HudBox(card, "SlotsBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", new Color(0.73f, 0.73f, 0.73f, 1), 0, 190, 670, 140);
        for (var i = 0; i < 5; i++)
        {
            SlotButton($"Order_Slot_{5 + i}", null, $"Ability {i + 1}", 10 + 130 * i, 200, 120, 120);
        }

        // Stance column: the mod's stance keys, then attach.
        AttachedRow(card, p, true);
        HudBox(card, "StancesBg", "SM_HUD_INFO_ACTION_SKILLS_ATTACHED_STANCES_BACKGROUND", grey, 670, 0, 130, 470);
        for (var i = 0; i < 3; i++)
        {
            var cmd = StanceCommands[i];
            var (get, set) = ModCommands[cmd];
            var c = p.UnfairOff ? default : Chord.Parse(get(p));
            var nm = Commands[i].name;
            HudSlot(card, "Stance", Commands[i].icons[0], c.Valid ? c.ToShortString() : "", c.Valid, p.UnfairOff ? 0.4f : 1f, 680, 10 + 105 * i, 110, 100,
                p.UnfairOff ? null : () => StartCapture($"{nm} (every unit)", false, (k, _) => Edit(pp => set(pp, k.Valid ? k.ToProfileString() : ""))), nm, "mod:" + cmd);
        }
        var attach = CommandEntry(4);
        var (ak, am) = string.IsNullOrEmpty(attach.Command) ? ("", false) : ActionKey(p, attach.Command);
        HudSlot(card, "Attach", attach.Icon, ak, am, p.Disabled ? 0.45f : 1f, 680, 340, 110, 120,
            p.Disabled || string.IsNullOrEmpty(attach.Command) ? null : () => CaptureActionKey("Attach to hero (every unit)", attach.Command), attach.Name);
    }

    private static readonly HashSet<string> _closedGroups = new();
    private static List<KeyConflict> _globalConflicts = new();
    private static readonly HashSet<string> _conflicted = new();
    // A conflict line was clicked: the row to show (scrolled into view once) and highlight.
    private static string _focus;
    private static bool _focusScroll;
    private static readonly Dictionary<string, (RectTransform row, string list)> _rowOf = new();

    internal static void RefreshOnModeChange() { if (Visible) Refresh(); }

    private static void BuildGlobal()
    {
        var p = Engine.Profile;
        _rowOf.Clear();
        _globalConflicts = p.Disabled ? new List<KeyConflict>() : KeyConflicts.Global(p);
        _conflicted.Clear();
        foreach (var c in _globalConflicts) foreach (var i in c.Items) _conflicted.Add(i.target);
        _badKeys.Clear();
        foreach (var t in _conflicted) _badKeys.Add(t);
        if (_focusScroll && _focus != null && _focus.StartsWith("game:"))
        {
            var fk = GameKeys.All()?.FirstOrDefault(k => "game:" + k.Path == _focus);
            if (fk != null) _closedGroups.Remove(fk.Group);
        }
        // Left: every game key at once, in two columns (no scrolling between related keys); numbered series as
        // strips, the unit keys on the default card as the game lays it out.
        var gk = PanelBox(_body, "GameKeys");
        Place(gk, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(-GlobalSideW - 16, 0));
        var hdr = Header(gk, "Game hotkeys");
        Place(hdr.GetComponent<RectTransform>(), new Vector2(0, 1), new Vector2(1, 1), new Vector2(16, -52), new Vector2(-16, -14));
        var spacer = new GameObject("Spacer", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        spacer.transform.SetParent(hdr, false);
        spacer.AddComponent<LayoutElement>().flexibleWidth = 1;
        Action toggleFair = () =>
        {
            if (Engine.Profile.EffectiveFair)
            {
                RankedGuard.OverrideMultiplayerFair();
                Edit(pp => { pp.FairMode = false; pp.Disabled = false; });
            }
            else
            {
                Edit(pp => { pp.FairMode = true; pp.Disabled = false; });
            }
        };
        Action resetKeys = () => { _confirmReset = true; Refresh(); };
        Action toggleDisable = () => Edit(pp => pp.Disabled = !pp.Disabled); // Fair mode is kept for when the mod is back on
        _clicks["button|Fair"] = toggleFair;
        _clicks["button|Reset"] = resetKeys;
        _clicks["button|Disable"] = toggleDisable;
        HoverTip(Button(hdr, "Fair", toggleFair, 96, 26, Panel2, active: p.EffectiveFair).GetComponent<RectTransform>(),
            "Keep only custom key rebinds; turns off all automation, quick-cast, multicast, mod hotkeys, and the buildings bar. Defaults on in multiplayer.");
        HoverTip(Button(hdr, "Reset", resetKeys, 96, 26, Panel2).GetComponent<RectTransform>(),
            "Reset all Better Hotkeys settings, overrides, plans, and game key rebinds back to defaults.");
        HoverTip(Button(hdr, "Disable", toggleDisable, 104, 26, Panel2, active: p.Disabled).GetComponent<RectTransform>(),
            "Turn the mod completely off so the base game handles all hotkeys. Your saved settings are kept.");
        var colA = Scroll(gk, Vector2.zero, new Vector2(0.5f, 1), new Vector2(18, 14), new Vector2(-12, -60), "globalLeft", false);
        var colB = Scroll(gk, new Vector2(0.5f, 0), Vector2.one, new Vector2(12, 14), new Vector2(-18, -60), "globalMiddle", false);
        BuildGameKeys(colA, colB, p);

        var right = Scroll(_body, new Vector2(1, 0), new Vector2(1, 1), new Vector2(-GlobalSideW, 0), Vector2.zero, "globalRight");
        right.GetComponent<VerticalLayoutGroup>().spacing = 3;
        if (_globalConflicts.Count > 0)
        {
            foreach (var c in _globalConflicts)
            {
                var target = c.Items.Select(i => i.target).FirstOrDefault(t => t.StartsWith("game:")) ?? c.Items[0].target;
                var b = Button(right, $"<color=#FF8E7B><size=12><b>CONFLICT</b></size></color>   <color=#FFFFFF><b>{c.Key.ToLabel()}</b></color>   {string.Join("  ·  ", c.Items.Select(i => I18n.T(i.name)))}   " +
                                      (string.IsNullOrEmpty(c.Effect) ? "" : $"<color=#9C968B><size=12>{I18n.T(c.Effect)}</size></color>"),
                    () => { _focus = target; _focusScroll = true; Refresh(); }, 560, 32, BadBg);
                var rt = b.GetComponent<RectTransform>();
                Hairline(rt, BadLine, 1f);
                LeftAccent(rt, Bad, 3f);
                var l = b.GetComponentInChildren<TextMeshProUGUI>();
                l.alignment = TextAlignmentOptions.Left; l.fontSize = 13.5f;
                Place(l.rectTransform, Vector2.zero, Vector2.one, new Vector2(14, 0), new Vector2(-10, 0));
            }
        }
        var locked = p.UnfairOff;
        Header(right, "Mod hotkeys");
        // The editor's own key (dow4.betterhotkeys.cfg, not the profile): never unbound.
        {
            var r = Row(right, 28);
            r.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.MiddleLeft;
            Label(r, "Open this editor", 14.5f, Text, TextAlignmentOptions.Left, 26, 300);
            KeyCell(r, OpenChord.ToString(), false, false, () => StartCapture("Open this editor", false, (c, _) =>
            {
                if (c.Valid && OpenKey != null) { OpenKey.Value = c.ToProfileString(); Refresh(); }
            }), false);
        }
        KeyRow(right, "Select closest idle builder", p.SelectIdleBuilders, (pp, v) => pp.SelectIdleBuilders = v, "SelectIdleBuilders", locked,
            "Selects the idle builder closest to your cursor (or all idle builders, depending on the default below). Double-tap centers the camera.");
        KeyRow(right, "Select all army", p.SelectAllArmy, (pp, v) => pp.SelectAllArmy = v, "SelectAllArmy", locked,
            "Selects all combat units, leaving repair-capable builders out.");
        KeyRow(right, "Deploy first reserve", p.DeployFirstReserve, (pp, v) => pp.DeployFirstReserve = v, "DeployFirstReserve", locked,
            "Deploys the first available squad from your reserve.");
        KeyRow(right, "Buy upgrade plan", p.BuyUpgradePlan, (pp, v) => pp.BuyUpgradePlan = v, "BuyUpgradePlan", locked,
            "Buys all affordable planned upgrades and research in Plan 1 for the selected squad(s) or building(s), in order, stopping when resources run out.");
        KeyRow(right, "Buy upgrade plan 2", p.BuyUpgradePlan2, (pp, v) => pp.BuyUpgradePlan2 = v, "BuyUpgradePlan2", locked,
            "Buys all affordable planned upgrades and research in Plan 2 for the selected squad(s) or building(s), in order, stopping when resources run out.");
        KeyRow(right, "Buy upgrade plan 3", p.BuyUpgradePlan3, (pp, v) => pp.BuyUpgradePlan3 = v, "BuyUpgradePlan3", locked,
            "Buys all affordable planned upgrades and research in Plan 3 for the selected squad(s) or building(s), in order, stopping when resources run out.");
        KeyRow(right, "Aggressive stance", p.StanceAggressive, (pp, v) => pp.StanceAggressive = v, "StanceAggressive", locked,
            "Switches the selected squads directly to Aggressive stance without cycling.");
        KeyRow(right, "Defensive stance", p.StanceDefensive, (pp, v) => pp.StanceDefensive = v, "StanceDefensive", locked,
            "Switches the selected squads directly to Defensive stance without cycling.");
        KeyRow(right, "Hold position", p.StanceHold, (pp, v) => pp.StanceHold = v, "StanceHold", locked,
            "Switches the selected squads directly to Hold Position stance without cycling.");
        Header(right, "Mod modifiers");
        ModRow(right, "Auto-cast toggle", p.AutoCastToggleModifier, (pp, v) => pp.AutoCastToggleModifier = v, locked: locked,
            tip: "Hold this modifier and press an ability's key to toggle its auto-cast on or off for all selected squads.");
        ModRow(right, "Remove from control group", p.RemoveFromGroupModifier, (pp, v) => pp.RemoveFromGroupModifier = v, locked: locked,
            tip: "Hold this modifier and press a control group key to remove the selected units from that group.");
        ModRow(right, "Auto-add unit type to control group", p.AutoAddToGroupModifier, (pp, v) => pp.AutoAddToGroupModifier = v, true, locked,
            tip: "Hold this modifier and press a control group key to automatically add future squads of the selected unit types to that group.");
        if (p.Buildings.Count > 0) Header(right, "Buildings");
        foreach (var (id, k) in p.Buildings.ToList())
        {
            var bid = id;
            KeyRow(right, bid, k, (pp, v) => { if (string.IsNullOrEmpty(v)) pp.Buildings.Remove(bid); else pp.Buildings[bid] = v; }, "Building:" + bid.Trim(), locked);
        }
        var main = -1;
        try { if (GameState.Selection != null && !GameState.Selection.WasCollected) main = GameState.Selection.MainSelection; } catch { }
        var mainId = GameState.EntityIdentifier(main);
        var isStructure = false;
        try { isStructure = GameState.EntityService?.GetEntityType(main) == KingArt.BattleLib.Entities.EntityType.Structure; } catch { }
        if (!locked && isStructure && mainId != null && !p.Buildings.ContainsKey(mainId))
            Button(right, $"Add key for {mainId}", () => StartCapture($"Key for building {mainId}", false,
                (c, _) => Edit(pp => { if (c.Valid) pp.Buildings[mainId] = c.ToProfileString(); })), 560, 34);

        Header(right, "Defaults");
        var layout = KeyNames.Layout;
        Toggle(right, $"Keyboard layout: {(layout == "Auto" ? $"{LayoutName(KeyNames.SystemLayout)} (auto)" : layout)}", () => Edit(pp =>
            KeyNames.SwitchLayout(pp, KeyNames.Layouts[(Array.IndexOf(KeyNames.Layouts, layout) + 1) % KeyNames.Layouts.Length])),
            tip: "Layout used to display key names on badges and in the editor (Auto reads your OS keyboard layout).");
        Toggle(right, $"Auto-cast reinforcement at spawn: {(p.ReinforcementAutoCastOn ? "on" : "off")}", () => Edit(pp =>
        {
            if (pp.ReinforcementAutoCastOn) pp.AutoCastByDefault.Remove(Profile.ReinforcementAutoCast);
            else pp.AutoCastByDefault.Add(Profile.ReinforcementAutoCast);
        }), locked, tip: "Automatically turns Reinforce auto-cast on for newly spawned squads.");
        Toggle(right, $"Quick-cast by default: {(p.QuickCast ? "on" : "off")}", () => Edit(pp => pp.QuickCast = !pp.QuickCast), locked,
            tip: "Targeted abilities cast immediately at the cursor on keypress, without needing a left click.");
        Toggle(right, $"Quick-cast attack-move: {(p.QuickAttackMove ? "on" : "off")}", () => Edit(pp => pp.QuickAttackMove = !pp.QuickAttackMove), locked,
            tip: "Attack-move orders immediately at the cursor on keypress, without needing a left click.");
        var multicast = Profile.ParseMode(p.AbilityMulticast) ?? SeveralUnitsMode.Default;
        Toggle(right, $"Ability multicast: {MulticastName(multicast)}",
            () => Edit(pp => pp.AbilityMulticast = multicast == SeveralUnitsMode.Default ? "Closest" : "Off"), locked,
            tip: "Controls whether casting an ability with multiple squads selected uses only the closest squad or lets the game cast with all."); // All units: per ability only
        Toggle(right, $"Building keys select: {(p.AllBuildings ? "All, spread orders" : "One at a time")}",
            () => Edit(pp => pp.BuildingSelection = pp.AllBuildings ? "One" : "All"), locked,
            tip: "All, spread orders: building hotkeys select every matching building and spread production/orders across them. One at a time: cycles one building per press.");
        Toggle(right, $"Buildings bar: {(p.BuildingsBar ? "on" : "off")}", () => Edit(pp => pp.BuildingsBar = !pp.BuildingsBar), locked,
            tip: "Shows a quick-access bar of your buildings on the HUD.");
        Toggle(right, $"Control groups: {(p.SeveralGroups ? "Several per unit" : "One per unit")}",
            () => Edit(pp => pp.ControlGroupMode = pp.SeveralGroups ? "One" : "Several"), locked,
            tip: "One per unit: adding a unit to a group removes it from others. Several per unit: a unit can belong to multiple control groups.");
        Toggle(right, $"Deploy reserve at the cursor: {(p.DeployReserveAtCursor ? "on" : "off")}", () => Edit(pp => pp.DeployReserveAtCursor = !pp.DeployReserveAtCursor), locked,
            tip: "Deploys reserve squads directly at the cursor position instead of waiting for a click.");
        Toggle(right, $"Box select leaves builders out: {(p.BoxSelectSkipsBuilders ? "on" : "off")}", () => Edit(pp => pp.BoxSelectSkipsBuilders = !pp.BoxSelectSkipsBuilders), locked,
            tip: "When box-selecting both combat units and repair-capable builders, keeps only the combat units selected.");
        Toggle(right, $"Idle builder hotkey: {(p.IdleBuilderAll ? "all idle builders" : "one per press")}",
            () => Edit(pp => pp.IdleBuilderSelection = pp.IdleBuilderAll ? "One" : "All"), locked,
            tip: "Choose whether the idle builder hotkey selects one builder per press (closest to cursor first) or all idle builders at once.");
        Toggle(right, $"Idle builders selected: {(p.IdleBuilderAllBuilders ? "all builders" : "repair-capable only")}",
            () => Edit(pp => pp.IdleBuilderFilter = pp.IdleBuilderAllBuilders ? "Repairers" : "Builders"), locked,
            tip: "Repair-capable only excludes combat squads that can also construct (such as Ork Boyz); all builders includes them.");
        // A BepInEx setting, not the profile's: it is about this install, and logs before a profile loads.
        Toggle(right, $"Detailed log: {(Plugin.DebugLog.Value ? "on" : "off")}", () =>
        {
            Plugin.DebugLog.Value = !Plugin.DebugLog.Value;
            Plugin.L.LogInfo($"Detailed log: {(Plugin.DebugLog.Value ? "on" : "off")}.");
            Refresh();
        }, tip: "Writes extra diagnostic lines to BepInEx/LogOutput.log for troubleshooting.");

        if (_focusScroll && _focus != null && _rowOf.TryGetValue(_focus, out var focused)) ScrollTo(focused.row, focused.list);
        _focusScroll = false;
    }

    /// <summary>Scroll a list so that the row is near its top.</summary>
    private static void ScrollTo(RectTransform row, string list)
    {
        if (!_scrollViews.TryGetValue(list, out var content)) return;
        try
        {
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            var top = -row.anchoredPosition.y - row.rect.height * (1 - row.pivot.y);
            var view = content.parent.GetComponent<RectTransform>().rect.height;
            var y = Mathf.Clamp(top - 60, 0, Mathf.Max(0, content.rect.height - view));
            content.anchoredPosition = new Vector2(content.anchoredPosition.x, y);
            _scrollY[list] = y;
        }
        catch (Exception e) { Plugin.Dbg($"Editor: scroll to row: {e.Message}"); }
    }

    /// <summary>The row of a conflict target: red key, gold background when a conflict line pointed at it.</summary>
    private static void MarkRow(Transform r, string target, string list)
    {
        _rowOf[target] = (r.GetComponent<RectTransform>(), list);
        if (_focus == target) r.gameObject.AddComponent<Image>().color = GoldDark;
    }

    private const float GlobalSideW = 560;

    /// <summary>The game's own hotkeys, every group at once: the first two groups (Game, Unit) on the left, the
    /// rest beside them. A numbered series (control groups, wargear 1-10...) is one strip; the unit keys are the
    /// default card; the other keys are captioned cells.</summary>
    private static void BuildGameKeys(Transform colA, Transform colB, Profile p)
    {
        var keys = GameKeys.All();
        if (keys == null)
        {
            Label(colA, "The game's keys aren't loaded yet (they are once a battle has started).", 14, Dim, TextAlignmentOptions.TopLeft, 40);
            return;
        }
        var groups = keys.GroupBy(k => k.Group).ToList();
        for (var gi = 0; gi < groups.Count; gi++)
        {
            var group = groups[gi];
            var col = gi < 2 ? colA : colB;
            var list = gi < 2 ? "globalLeft" : "globalMiddle";
            var clashes = group.Count(k => _conflicted.Contains("game:" + k.Path));
            var title = group.Key
                .Replace(" Hotkeys", "").Replace("快速鍵", "").Replace(" 단축키", "")
                .Replace("Raccourcis des ", "").Replace("Raccourcis du ", "").Replace("Raccourcis d'", "").Replace("Raccourcis de ", ""); // the game's group name, its "hotkeys" word dropped
            var note = clashes > 0 ? $"<color=#FF5533>{clashes} conflict{(clashes > 1 ? "s" : "")}</color>" : "";
            var gh = Label(col, $"{I18n.T(title).ToUpperInvariant()}   <size=12><color=#A89F92>{note}</color></size>", 14, HudGold, TextAlignmentOptions.BottomLeft, 24);
            gh.characterSpacing = 5;
            var rule = Box(col, "Rule", new Color(HudGold.r, HudGold.g, HudGold.b, 0.3f));
            rule.gameObject.AddComponent<LayoutElement>().preferredHeight = 1;
            var rest = group.ToList();
            if (gi == 1)
            {
                // The card's slots, stances, melee / ranged and attach are the default card; the keys it doesn't
                // show stay as cells.
                DefaultCard(col, p);
                var style = CommandEntry(3).Command;
                rest = rest.Where(k => !k.Path.StartsWith("InGameCommands/Order_Slot_") && k.Path != "InGameCommands/AttachHero" &&
                                       !string.Equals(k.Path, style, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            // The control-group modifiers go under the control groups, named for what they do there.
            var groupMods = rest.Where(k => GroupModifiers.ContainsKey(k.Path)).ToList();
            rest = rest.Where(k => !GroupModifiers.ContainsKey(k.Path)).ToList();
            // HQ and research structure join the production structures on one line: HQ, 1, 2, 3, Research.
            var hq = rest.FirstOrDefault(k => k.Path == "Gameplay/SelectHq");
            var research = rest.FirstOrDefault(k => k.Path == "Gameplay/SelectResearch");
            if (rest.Any(k => k.Action.StartsWith("SelectProd"))) rest = rest.Where(k => k != hq && k != research).ToList();
            else hq = research = null;
            // Demolish and Set Rally Point join the structure abilities on one line: 1-4, Demolish, Rally point.
            var structOrders = rest.Where(k => k.Map == "InGameStructureCommands" && k.Action.StartsWith("Structure_Order_Slot_")).OrderBy(k => k.Action).ToList();
            if (structOrders.Count > 0 && rest.Any(k => k.Action.StartsWith("Structure_Skill_"))) rest = rest.Where(k => !structOrders.Contains(k)).ToList();
            else structOrders.Clear();
            string Family(GameKey k) => k.Action.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            var cells = new List<GameKey>();
            for (var i = 0; i < rest.Count; i++)
            {
                var fam = Family(rest[i]);
                var run = rest.Skip(i).TakeWhile(k => Family(k) == fam && k.Action != fam).ToList();
                if (run.Count >= 3)
                {
                    if (cells.Count > 0) { CellRows(col, p, cells, list); cells.Clear(); }
                    if (fam == "SelectProd")
                    {
                        var all = new List<GameKey>(); var caps = new List<string>();
                        if (hq != null) { all.Add(hq); caps.Add(I18n.T("HQ")); }
                        for (var n = 0; n < run.Count; n++) { all.Add(run[n]); caps.Add((n + 1).ToString()); }
                        if (research != null) { all.Add(research); caps.Add(I18n.T("Research")); }
                        KeyStrip(col, p, all, list, I18n.T("Select Structure"), caps);
                    }
                    else if (fam == "Structure_Skill_" && structOrders.Count > 0)
                    {
                        var all = new List<GameKey>(run); var caps = run.Select((_, n) => (n + 1).ToString()).ToList();
                        foreach (var k in structOrders) { all.Add(k); caps.Add(ShortName(k.Name)); }
                        KeyStrip(col, p, all, list, null, caps);
                    }
                    else KeyStrip(col, p, run, list);
                    if (fam == "QuickSelectGroup" && groupMods.Count > 0) { GroupModifierRow(col, p, groupMods, list); groupMods.Clear(); }
                    i += run.Count - 1;
                }
                else cells.Add(rest[i]);
            }
            if (cells.Count > 0) CellRows(col, p, cells, list);
            if (groupMods.Count > 0) GroupModifierRow(col, p, groupMods, list);
        }
    }

    /// <summary>The game's control-group modifiers ("Map/Action" -> what it does with a group key), tested in game
    /// (group_modifiers spec). The game's Controls menu names them by key, and wrongly: its "Left Shift" is either
    /// Shift; its "Control" is left Ctrl only and creates no group (Control, either Ctrl, does: not in its menu).</summary>
    internal static readonly Dictionary<string, string> GroupModifiers = new()
    {
        ["Gameplay/Control"] = "Create group",
        ["Gameplay/Shift"] = "Add to group",
    };

    /// <summary>The control-group modifiers on one line under the control groups, captioned by what they do.</summary>
    private static void GroupModifierRow(Transform col, Profile p, List<GameKey> mods, string list)
    {
        var r = Row(col, 48);
        r.GetComponent<HorizontalLayoutGroup>().spacing = 8;
        r.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.MiddleLeft;
        var nl = Label(r, I18n.T("Control group modifiers"), 15, Text, TextAlignmentOptions.Left, 40, 156);
        nl.enableWordWrapping = true;
        foreach (var k in mods.OrderBy(k => GroupModifiers.Keys.ToList().IndexOf(k.Path)))
        {
            var caption = I18n.T(GroupModifiers[k.Path]);
            var named = new GameKey { Path = k.Path, Map = k.Map, Action = k.Action, Name = caption, Group = k.Group, Keys = k.Keys,
                                      IsModifier = k.IsModifier, CompositeOnly = k.CompositeOnly, Order = k.Order };
            GameKeyCell(r, p, named, caption, 108, false, list);
        }
    }

    /// <summary>A numbered series on one line: its name, then one small key per number (numbers above).</summary>
    private static void KeyStrip(Transform col, Profile p, List<GameKey> run, string list, string title = null, List<string> captions = null)
    {
        var r = Row(col, 46);
        r.GetComponent<HorizontalLayoutGroup>().spacing = 4;
        r.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.MiddleLeft;
        var name = title ?? System.Text.RegularExpressions.Regex.Replace(run[0].Name, @"\s*\d+$", "");
        var nl = Label(r, name, 15, Text, TextAlignmentOptions.Left, 40, 156);
        nl.enableWordWrapping = true;
        var n = 0;
        foreach (var k in run)
        {
            var caption = captions != null ? captions[n] : (n + 1).ToString();
            n++;
            GameKeyCell(r, p, k, caption, caption.Length <= 3 ? 42 : Math.Max(72, caption.Length * 7.5f), true, list);
        }
    }

    /// <summary>Single keys as captioned cells, several to a line.</summary>
    private static void CellRows(Transform col, Profile p, List<GameKey> cells, string list)
    {
        for (var i = 0; i < cells.Count; i += 5)
        {
            var r = Row(col, 48);
            r.GetComponent<HorizontalLayoutGroup>().spacing = 8;
            foreach (var k in cells.Skip(i).Take(5)) GameKeyCell(r, p, k, ShortName(k.Name), 108, false, list);
        }
    }

    private static string ShortName(string name)
    {
        name = name.Replace("Cycle Selected Units", "Cycle units").Replace("Scroll To Notification", "To notification")
                   .Replace("Counter-Clockwise", "CCW").Replace("Counter Clockwise", "CCW").Replace("Clockwise", "CW");
        foreach (var w in new[] { "Select ", "Toggle ", "Scroll Camera ", "Rotate Camera ", " Camera", "Camera ", " Modifier" })
            name = name.Replace(w, w.Trim() == "Rotate Camera" ? "Rotate " : " ").Trim();
        return name;
    }

    /// <summary>One game key as a cell: the key (gold frame when the player changed it, red when it clashes), its
    /// caption under it (a number in a strip); under a changed key, a click on the caption gives the game's key back.</summary>
    private static void GameKeyCell(Transform row, Profile p, GameKey k, string caption, float w, bool numbered, string list)
    {
        var path = k.Path;
        var cell = new GameObject("Cell", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        cell.transform.SetParent(row, false);
        var v = cell.AddComponent<VerticalLayoutGroup>();
        v.spacing = 1; v.childForceExpandHeight = false; v.childForceExpandWidth = true; v.childControlHeight = true; v.childControlWidth = true;
        var cle = cell.AddComponent<LayoutElement>(); cle.preferredWidth = w; cle.minWidth = w; cle.flexibleWidth = 0; cle.preferredHeight = 46;
        MarkRow(cell.transform, "game:" + path, list);
        var bad = _conflicted.Contains("game:" + path);
        var original = k.Keys;
        if (string.IsNullOrEmpty(original) && p.GameKeys.TryGetValue(path, out var saved) && saved != "(composite)") original = saved;
        if (numbered) Label(cell.transform, caption, 12, Dim, TextAlignmentOptions.Center, 14);
        if (k.CompositeOnly)
        {
            KeyCellIn(cell.transform, "…", false, false, null, w);
            if (!numbered) Label(cell.transform, caption, 12, Dim, TextAlignmentOptions.Center, 16).enableWordWrapping = false;
            return;
        }
        var queue = k.Action == "QueueOrder";
        var mine = p.Disabled ? null
                 : queue ? (string.IsNullOrWhiteSpace(p.QueueModifier) ? null : p.QueueModifier)
                 : p.GameActionKeys.TryGetValue(path, out var val) && !string.IsNullOrWhiteSpace(val) ? val : null;
        var isBad = !p.Disabled && bad;
        string Show(string text) => string.IsNullOrEmpty(text) || text == GameActions.None ? "—" : text == "Prior" ? "PgUp" : text == "Next" ? "PgDn" :
            string.Join("/", text.Split(" / ").Take(1).Select(t => t.Contains('+') || Chord.Parse(t).Valid && !k.IsModifier ? (w < 60 ? Chord.Parse(t).ToShortString() : Chord.Parse(t).ToString()) : t));
        string Nice(string t) => t.Replace("Prior", "PgUp").Replace("Next", "PgDn");
        Action open = p.Disabled ? null : () => StartCapture($"{k.Name} ({k.Group})", k.IsModifier,
            (c, _) => Edit(pp =>
            {
                var text = k.IsModifier ? ModifierText(c) : c.Valid ? c.ToProfileString() : "";
                if (queue) pp.QueueModifier = text;
                else SetGameKey(pp, path, text); // Clear: no key; Revert gives the game's back
            }), revert: mine == null ? null : () => Edit(pp => { if (queue) pp.QueueModifier = ""; else pp.GameActionKeys.Remove(path); }));
        if (open != null) _clicks["action|" + path] = open;
        KeyCellIn(cell.transform, Nice(Show(mine ?? original)), mine != null, isBad, open, w);
        if (numbered) return;
        // A key of yours: its caption in gold (the rebind popup's Revert to game key gives the game's back).
        var cl = Label(cell.transform, caption, 12, isBad ? Bad : mine != null ? GoldLight : Dim, TextAlignmentOptions.Center, 16);
        cl.enableWordWrapping = false; Clip(cl);
    }

    private static void KeyCellIn(Transform cell, string text, bool mine, bool bad, Action click, float w)
    {
        var empty = text == "—";
        var colour = click == null ? "#625E57" : bad ? "#FF8C7A" : mine ? "#E8C772" : empty ? "#625E57" : "#E8E3D9";
        var fill = click == null ? Well : bad ? BadBg : mine ? GoldDark : empty ? Well : Panel2;
        var b = Button(cell, $"<color={colour}>{(empty ? text : $"<b>{text}</b>")}</color>", () => click?.Invoke(), w, 30, fill);
        var l = b.GetComponentInChildren<TextMeshProUGUI>();
        l.fontSize = 14.5f; l.enableWordWrapping = false;
        Place(l.rectTransform, Vector2.zero, Vector2.one, new Vector2(2, 1), new Vector2(-2, -1));
        var rt = b.GetComponent<RectTransform>();
        if (bad && click != null) Frame(rt, "Generic_Frame_ChamferedEdge_5px", 2.2f, Bad);
        else if (mine && click != null) ActiveFrame(rt);
        else if (empty || click == null) Frame(rt, "Generic_Frame_ChamferedEdge_5px", 2.2f, Line);
    }

    private static void GameKeyRow(Transform col, Profile p, GameKey k)
    {
        var r = Row(col, 34);
        var path = k.Path;
        var bad = _conflicted.Contains("game:" + path);
        MarkRow(r, "game:" + path, "globalLeft");
        Label(r, bad ? $"<color=#FF5533>{I18n.T(k.Name)}</color>" : k.Name, 15, Text, TextAlignmentOptions.Left, 30, 270);
        // The keys read from the game at this start (the mod's rebinds taken out); the saved snapshot as a fallback.
        var original = k.Keys;
        if (string.IsNullOrEmpty(original) && p.GameKeys.TryGetValue(path, out var saved) && saved != "(composite)") original = saved;
        if (k.CompositeOnly)
        {
            Label(r, "<color=#A6A6A6>several keys (change them in the game's Controls menu)</color>", 13, Dim, TextAlignmentOptions.Left, 30, 280);
            return;
        }
        // The queue modifier keeps its own profile setting (QueueModifier), as before.
        var queue = k.Action == "QueueOrder";
        var mine = queue ? (string.IsNullOrWhiteSpace(p.QueueModifier) ? null : p.QueueModifier)
                 : p.GameActionKeys.TryGetValue(path, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
        string Show(string text) => string.IsNullOrEmpty(text) || text == GameActions.None ? "(none)" :
            string.Join(" / ", text.Split(" / ").Select(t => t.Contains('+') || Chord.Parse(t).Valid && !k.IsModifier ? Chord.Parse(t).ToString() : t));
        var shown = bad ? $"<color=#FF5533>{Show(mine ?? original)}</color>" : mine != null ? $"<color=#F0CA6A>{Show(mine)}</color>" : Show(original);
        Button(r, shown, () => StartCapture($"{k.Name} ({k.Group})", k.IsModifier,
            (c, _) => Edit(pp =>
            {
                var text = k.IsModifier ? ModifierText(c) : c.Valid ? c.ToProfileString() : "";
                if (queue) pp.QueueModifier = text;
                else SetGameKey(pp, path, text); // Clear: no key; "Game key" gives it back
            })), 190, 30);
        if (mine != null) Button(r, "Game key", () => Edit(pp => { if (queue) pp.QueueModifier = ""; else pp.GameActionKeys.Remove(path); }), 90, 30);
    }

    private static void KeyRow(Transform parent, string label, string value, Action<Profile, string> set, string mod = null, bool locked = false, string tip = null)
    {
        var r = Row(parent, 28);
        r.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.MiddleLeft;
        HoverTip(r.GetComponent<RectTransform>(), tip);
        var target = mod == null ? null : "mod:BetterHotkeys/" + mod;
        var bad = !locked && target != null && _conflicted.Contains(target);
        if (target != null) MarkRow(r, target, "globalRight");
        Label(r, bad ? $"<color=#FF8C7A><b>{I18n.T(label)}</b></color>" : label, 14.5f, locked ? Dim : Text, TextAlignmentOptions.Left, 26, 300);
        var set1 = !locked && !string.IsNullOrEmpty(value);
        KeyCell(r, set1 ? Chord.Parse(value).ToString() : "—", set1, bad, locked ? null : () => StartCapture(label, false,
            (c, _) => Edit(pp => set(pp, c.Valid ? c.ToProfileString() : ""))), false);
        ClearX(r, set1 ? () => Edit(pp => set(pp, "")) : null);
    }

    private static void ModRow(Transform parent, string label, string value, Action<Profile, string> set, bool combo = false, bool locked = false, string tip = null)
    {
        var r = Row(parent, 28);
        r.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.MiddleLeft;
        HoverTip(r.GetComponent<RectTransform>(), tip);
        Label(r, label, 14.5f, locked ? Dim : Text, TextAlignmentOptions.Left, 26, 300);
        var set1 = !locked && !string.IsNullOrEmpty(value);
        KeyCell(r, set1 ? value : $"{I18n.T("game")} / {I18n.T("off")}", set1, false, locked ? null : () => StartCapture(label, true,
            (c, _) => { var v = _comboText ?? ModifierText(c); Edit(pp => set(pp, v)); }, combo), false);
        ClearX(r, set1 ? () => Edit(pp => set(pp, "")) : null);
    }

    /// <summary>The small clear button at the end of a key row (an empty slot when there is nothing to clear).</summary>
    private static void ClearX(Transform row, Action click)
    {
        var b = Button(row, click == null ? "" : "×", () => click?.Invoke(), 28, 26, click == null ? Clear : Well);
        if (click != null) Hairline(b.GetComponent<RectTransform>(), Line, 1f);
        var l = b.GetComponentInChildren<TextMeshProUGUI>();
        if (l != null) { l.fontSize = 16; l.color = Dim; }
    }

    // ---------- sprites ----------

    private static Dictionary<string, Sprite> _sprites;
    private static List<SpriteAtlas> _atlases;

    /// <summary>The first of the names that resolves to a sprite.</summary>
    private static Sprite Icon(params string[] names)
    {
        foreach (var n in names)
        {
            var s = Icon(n);
            if (s != null) return s;
        }
        return null;
    }

    internal static Sprite Icon(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        string atlas = null;
        var cut = name.LastIndexOf("$$", StringComparison.Ordinal); // "UpgradeIconsAtlas$$Icon_Order_Retreat"
        if (cut >= 0) { atlas = name.Substring(0, cut); name = name.Substring(cut + 2); }
        _sprites ??= new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);
        if (_sprites.TryGetValue(name, out var s) && (s == null || !s.WasCollected)) return s;
        s = null;
        // The game's own icon cache (what the HUD's ImageBinding uses): loads the atlas even in the main menu.
        if (atlas != null)
            try { s = KingArt.Ui.Public.MVVM.ImageBinding.SpriteAtlasPool?.Retrieve(atlas)?.GetSprite(name); }
            catch (Exception e) { Plugin.Dbg($"Editor: atlas {atlas}: {e.Message}"); }
        if (s != null) { _sprites[name] = s; return s; }
        try
        {
            _atlases ??= Resources.FindObjectsOfTypeAll<SpriteAtlas>().Where(a => a != null).ToList();
            foreach (var a in _atlases)
            {
                if (a == null || a.WasCollected) continue;
                s = a.GetSprite(name);
                if (s != null) break;
            }
            if (s == null)
                foreach (var sp in Resources.FindObjectsOfTypeAll<Sprite>())
                    if (sp != null && string.Equals(sp.name, name, StringComparison.OrdinalIgnoreCase)) { s = sp; break; }
        }
        catch (Exception e) { Plugin.Dbg($"Editor: sprite {name}: {e.Message}"); }
        if (s == null) Plugin.Dbg($"Editor: no sprite named {name}{(atlas != null ? $" in {atlas}" : "")}.");
        _sprites[name] = s; // a miss is retried the next time the editor opens (atlases load later in battle)
        return s;
    }

    private static Sprite HudSprite(string name) => Icon(name);

    // ---------- uGUI helpers ----------

    private static Color Hex(string h, float a = 1f) =>
        new(Convert.ToInt32(h.Substring(0, 2), 16) / 255f, Convert.ToInt32(h.Substring(2, 2), 16) / 255f, Convert.ToInt32(h.Substring(4, 2), 16) / 255f, a);

    private static void Place(RectTransform r, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax)
    {
        r.anchorMin = aMin; r.anchorMax = aMax; r.offsetMin = oMin; r.offsetMax = oMax;
    }

    private static RectTransform Box(Transform parent, string name, Color color, Sprite sprite = null)
    {
        var go = new GameObject(name, Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(parent, false);
        var img = go.AddComponent<Image>();
        img.color = color;
        if (sprite != null) { img.sprite = sprite; img.type = sprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple; img.preserveAspect = sprite.border == Vector4.zero; }
        return go.GetComponent<RectTransform>();
    }

    // The skin: warm iron & muted antique bronze fills (matching the HUD's selected stance), zero glare.
    private static readonly Color ActiveFill = Hex("332A18"), ButtonFill = Hex("1E1D1C"),
        ActiveFrameTint = new(0.95f, 0.82f, 0.54f, 0.90f);

    /// <summary>Subtle antique-bronze frame for selected buttons and customized keycaps: same steel geometry as inactive buttons, gently gilded.</summary>
    private static void ActiveFrame(RectTransform r)
    {
        Frame(r, "MAINMENU_BUTTON_BG_FRAME_atlas", 2.6f, ActiveFrameTint);
        Hairline(r, new Color(Gold.r, Gold.g, Gold.b, 0.45f), 1f);
    }

    /// <summary>The game's own menu background texture (tiled, as InGameMenu and SettingsWindow draw it), falling back to a flat fill.</summary>
    private static RectTransform MenuBg(Transform parent, string name, Color fallback, float alpha = 0.99f)
    {
        var bg = Icon("MAINMENU_BACKGROUND_atlas", "MAINMENU_BACKGROUND");
        var r = Box(parent, name, bg != null ? new Color(1f, 1f, 1f, alpha) : fallback, bg);
        if (bg != null)
        {
            var img = r.GetComponent<Image>();
            img.type = Image.Type.Tiled;
            img.preserveAspect = false;
        }
        return r;
    }

    /// <summary>A crisp 1px hairline border around a rect (replaces chunky 9-slice metal frames on small controls).</summary>
    private static void Hairline(RectTransform r, Color color, float t = 1f)
    {
        void Edge(string n, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax)
        {
            var e = Box(r, n, color);
            e.GetComponent<Image>().raycastTarget = false;
            var le = e.gameObject.AddComponent<LayoutElement>();
            le.ignoreLayout = true;
            Place(e, aMin, aMax, oMin, oMax);
        }
        Edge("BTop", new Vector2(0, 1), new Vector2(1, 1), new Vector2(0, -t), Vector2.zero);
        Edge("BBot", new Vector2(0, 0), new Vector2(1, 0), Vector2.zero, new Vector2(0, t));
        Edge("BLeft", new Vector2(0, 0), new Vector2(0, 1), Vector2.zero, new Vector2(t, 0));
        Edge("BRight", new Vector2(1, 0), new Vector2(1, 1), new Vector2(-t, 0), Vector2.zero);
    }

    /// <summary>A crisp vertical accent bar on the left edge of a selected row or alert banner.</summary>
    private static void LeftAccent(RectTransform r, Color color, float w = 2f)
    {
        var e = Box(r, "Accent", color);
        e.GetComponent<Image>().raycastTarget = false;
        e.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        Place(e, new Vector2(0, 0), new Vector2(0, 1), Vector2.zero, new Vector2(w, 0));
    }

    /// <summary>A 9-sliced game frame over the whole rect (no fill); multiplier shrinks the sprite's borders.</summary>
    private static RectTransform Frame(RectTransform r, string sprite, float multiplier = 1f, Color? tint = null)
    {
        var s = HudSprite(sprite);
        if (s == null) return null;
        var f = Box(r, "Frame", tint ?? Color.white, s);
        var img = f.GetComponent<Image>();
        img.raycastTarget = false; img.fillCenter = false; img.preserveAspect = false;
        if (s.border != Vector4.zero) { img.type = Image.Type.Sliced; img.pixelsPerUnitMultiplier = multiplier; }
        Place(f, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        return f;
    }

    /// <summary>A subtly recessed panel over the window's menu texture, framed by the game's steel generic box.</summary>
    private static RectTransform PanelBox(Transform parent, string name)
    {
        var r = Box(parent, name, new Color(0f, 0f, 0f, 0.25f));
        Frame(r, "MAINMENU_GENERIC_BOX_atlas", 1f);
        return r;
    }

    /// <summary>A section title on the game's tooltip header strip: antique-brass caps, dim note after it.</summary>
    private static Transform Header(Transform parent, string title, string note = null, Color? color = null)
    {
        var r = Row(parent, 32);
        var rt = r.GetComponent<RectTransform>();
        var strip = HudSprite("HUD_TOOLTIP_INNER_FRAME_HEADER");
        if (strip != null)
        {
            var bg = Box(r, "Strip", new Color(0.88f, 0.88f, 0.88f, 0.92f), strip);
            var img = bg.GetComponent<Image>();
            img.raycastTarget = false; img.preserveAspect = false; img.type = Image.Type.Sliced; img.pixelsPerUnitMultiplier = 2f;
            bg.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            Place(bg, Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
        }
        var h = r.GetComponent<HorizontalLayoutGroup>();
        h.padding = new RectOffset { left = 12, right = 8, top = 2, bottom = 0 };
        h.childAlignment = TextAnchor.MiddleLeft;
        var t = Label(r, I18n.T(title).ToUpperInvariant(), 17, color ?? HudGold, TextAlignmentOptions.Left, 28, font: _headerFont);
        t.enableWordWrapping = false; t.characterSpacing = 3;
        t.GetComponent<LayoutElement>().preferredWidth = -1;
        if (!string.IsNullOrEmpty(note))
        {
            var n = Label(r, note, 12.5f, Dim, TextAlignmentOptions.Left, 28);
            n.enableWordWrapping = false;
        }
        _ = rt;
        return r;
    }

    private static TextMeshProUGUI Label(Transform parent, string text, float size, Color color, TextAlignmentOptions align, float height = 0, float width = 0, TMP_FontAsset font = null)
    {
        var go = new GameObject("Text", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(parent, false);
        var t = go.AddComponent<TextMeshProUGUI>();
        var shown = I18n.T(text);
        // The header face (Grenze) has no CJK glyphs and no fallback: such text takes the body face, whose
        // fallback fonts are the game's own.
        var face = font == _headerFont && HasCjk(shown) ? _font : font ?? _font;
        if (face != null) t.font = face;
        t.text = shown; t.fontSize = size; t.color = color; t.alignment = align;
        t.enableWordWrapping = true;
        t.raycastTarget = false;
        if (height > 0 || width > 0)
        {
            var le = go.AddComponent<LayoutElement>();
            if (height > 0) le.preferredHeight = height;
            if (width > 0) le.preferredWidth = width;
        }
        return t;
    }

    private static Button Button(Transform parent, string text, Action click, float width, float height = 36, Color? color = null, bool active = false, bool header = false)
    {
        var fill = color ?? Panel2;
        var r = Box(parent, "Button", fill);
        var b = r.gameObject.AddComponent<Button>();
        b.targetGraphic = r.GetComponent<Image>();
        b.onClick.AddListener((UnityAction)(() =>
        {
            try { click(); } catch (Exception e) { Plugin.L.LogError($"Editor: {e}"); }
        }));
        var colors = b.colors;
        colors.normalColor = Color.white;
        colors.highlightedColor = new Color(0.96f, 0.96f, 0.96f, 1f);
        colors.pressedColor = new Color(0.78f, 0.78f, 0.78f, 1f);
        colors.selectedColor = new Color(0.96f, 0.96f, 0.96f, 1f);
        colors.disabledColor = new Color(0.78f, 0.78f, 0.78f, 0.5f);
        colors.fadeDuration = 0.1f;
        b.colors = colors;
        var le = r.gameObject.AddComponent<LayoutElement>();
        le.preferredWidth = width; le.preferredHeight = height;
        r.sizeDelta = new Vector2(width, height);
        // Game's steel button frame on dark charcoal fill; active uses muted antique-bronze fill + gently gilded steel frame.
        var on = active || fill == Gold;
        if (on) r.GetComponent<Image>().color = ActiveFill;
        else if (fill == Panel2 || fill == Panel || fill == Bg) r.GetComponent<Image>().color = ButtonFill;
        if (on) ActiveFrame(r);
        else if (fill != Clear && fill != Off && fill != GoldDark && fill != BadBg && fill != Well) Frame(r, "MAINMENU_BUTTON_BG_FRAME_atlas", 2.6f);
        if (!string.IsNullOrEmpty(text))
        {
            var textColor = on || fill == GoldDark ? GoldLight : fill == Off ? Dim : Text;
            var l = Label(r, text, 14.5f, textColor, TextAlignmentOptions.Center, font: header ? _headerFont : null);
            Place(l.rectTransform, Vector2.zero, Vector2.one, new Vector2(6, 2), new Vector2(-6, -2));
        }
        return b;
    }

    /// <summary>A default: its name, then its value. On/off is a pair with antique brass on the chosen one; any
    /// other value is a crisp iron button that goes to the next value.</summary>
    private static void Toggle(Transform parent, string text, Action click, bool locked = false, string tip = null)
    {
        var cut = text.IndexOf(": ", StringComparison.Ordinal);
        if (!locked) _clicks["toggle|" + (cut < 0 ? text : text.Substring(0, cut))] = click; // (tests)
        if (cut < 0)
        {
            var b0 = Button(parent, text, locked ? () => { } : click, 520, 30, locked ? Off : Panel2);
            HoverTip(b0.GetComponent<RectTransform>(), tip);
            return;
        }
        var value = text.Substring(cut + 2);
        var r = Row(parent, 27);
        HoverTip(r.GetComponent<RectTransform>(), tip);
        var h = r.GetComponent<HorizontalLayoutGroup>();
        h.childAlignment = TextAnchor.MiddleLeft; h.spacing = 4;
        var l = Label(r, text.Substring(0, cut), 14, locked ? Dim : Text, TextAlignmentOptions.Left, 26, 274);
        l.enableWordWrapping = false; Clip(l);
        if (value == "on" || value == "off")
        {
            foreach (var v in new[] { "off", "on" })
            {
                var b = Button(r, v, () => { if (!locked && v != value) click(); }, 100, 26, locked ? Off : Panel2, active: !locked && v == value);
                b.GetComponentInChildren<TextMeshProUGUI>().fontSize = 13.5f;
            }
            return;
        }
        var c = Button(r, locked ? value : $"{value}  <color=#9C968B>›</color>", locked ? () => { } : click, 204, 26, locked ? Off : Panel2);
        c.GetComponentInChildren<TextMeshProUGUI>().fontSize = 13.5f;
    }

    /// <summary>A Windows keyboard layout id as people know it.</summary>
    private static string LayoutName(string id) => (id ?? "").ToUpperInvariant() switch
    {
        "0000040C" or "0000080C" or "0000140C" => "AZERTY",
        "00000407" or "00000807" => "QWERTZ",
        "00000409" or "00000809" => "QWERTY",
        // Chinese (Taiwan, PRC, Hong Kong, Singapore, Macau), Japanese and Korean keyboards print QWERTY letters (their
        // IMEs, e.g. E0080404, keep the language id in the last four digits).
        var x when x.Length == 8 && new[] { "0404", "0804", "0C04", "1004", "1404", "0411", "0412" }.Any(x.EndsWith) => "QWERTY",
        _ => string.IsNullOrEmpty(id) ? "system" : id,
    };

    private static Transform Row(Transform parent, float height)
    {
        var go = new GameObject("Row", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(parent, false);
        var h = go.AddComponent<HorizontalLayoutGroup>();
        h.spacing = 8; h.childForceExpandWidth = false; h.childForceExpandHeight = false;
        h.childControlWidth = true; h.childControlHeight = true;
        go.AddComponent<LayoutElement>().preferredHeight = height;
        return go.transform;
    }

    private static Transform Row(Transform parent, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax)
    {
        var t = Row(parent, oMax.y - oMin.y);
        Place(t.GetComponent<RectTransform>(), aMin, aMax, oMin, oMax);
        return t;
    }

    private static Transform Column(RectTransform parent)
    {
        var go = new GameObject("Column", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        go.transform.SetParent(parent, false);
        Place(go.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, new Vector2(12, 12), new Vector2(-12, -12));
        var v = go.AddComponent<VerticalLayoutGroup>();
        v.spacing = 6; v.childForceExpandHeight = false; v.childForceExpandWidth = true;
        v.childControlHeight = true; v.childControlWidth = true;
        v.childAlignment = TextAnchor.UpperLeft;
        return go.transform;
    }

    /// <summary>A scrolling area for freely placed content (At / HudBox coordinates from its top-left); call
    /// FitContent once it is drawn.</summary>
    private static RectTransform ScrollPane(Transform parent, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax, string id)
    {
        var frame = Box(parent, "ScrollPane", Clear);
        Place(frame, aMin, aMax, oMin, oMax);
        var sr = frame.gameObject.AddComponent<ScrollRect>();
        var view = new GameObject("Viewport", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        view.transform.SetParent(frame, false);
        view.AddComponent<RectMask2D>();
        var vr = view.GetComponent<RectTransform>();
        Place(vr, Vector2.zero, Vector2.one, Vector2.zero, new Vector2(-14, 0));
        var content = new GameObject("Content", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        content.transform.SetParent(view.transform, false);
        var cr = content.GetComponent<RectTransform>();
        cr.anchorMin = new Vector2(0, 1); cr.anchorMax = new Vector2(1, 1); cr.pivot = new Vector2(0.5f, 1);
        cr.offsetMin = Vector2.zero; cr.offsetMax = Vector2.zero;
        sr.viewport = vr; sr.content = cr; sr.horizontal = false; sr.vertical = true;
        sr.scrollSensitivity = 30;
        sr.movementType = ScrollRect.MovementType.Clamped;
        _scrollViews[id] = cr;
        return cr;
    }

    /// <summary>Size a ScrollPane's content to what was drawn in it, and put back its scroll position.</summary>
    private static void FitContent(RectTransform content)
    {
        var bottom = 0f;
        for (var i = 0; i < content.childCount; i++)
        {
            var r = content.GetChild(i).GetComponent<RectTransform>();
            if (r != null) bottom = Math.Min(bottom, r.offsetMin.y);
        }
        content.sizeDelta = new Vector2(0, -bottom + 12);
        foreach (var (id, rt) in _scrollViews)
            if (rt == content && _scrollY.TryGetValue(id, out var y)) content.anchoredPosition = new Vector2(content.anchoredPosition.x, y);
    }

    /// <summary>A vertical scrolling list filling the given rect; returns the content transform.</summary>
    private static Transform Scroll(Transform parent, Vector2 aMin, Vector2 aMax, Vector2 oMin, Vector2 oMax, string id = null, bool framed = true)
    {
        var frame = framed ? PanelBox(parent, "Scroll") : Box(parent, "Scroll", Clear);
        Place(frame, aMin, aMax, oMin, oMax);
        var sr = frame.gameObject.AddComponent<ScrollRect>();
        var view = new GameObject("Viewport", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        view.transform.SetParent(frame, false);
        view.AddComponent<RectMask2D>();
        var vr = view.GetComponent<RectTransform>();
        Place(vr, Vector2.zero, Vector2.one, framed ? new Vector2(14, 14) : Vector2.zero, framed ? new Vector2(-14, -14) : Vector2.zero);
        var content = new GameObject("Content", Il2CppInterop.Runtime.Il2CppType.Of<RectTransform>());
        content.transform.SetParent(view.transform, false);
        var cr = content.GetComponent<RectTransform>();
        cr.anchorMin = new Vector2(0, 1); cr.anchorMax = new Vector2(1, 1); cr.pivot = new Vector2(0.5f, 1);
        cr.offsetMin = Vector2.zero; cr.offsetMax = Vector2.zero;
        var v = content.AddComponent<VerticalLayoutGroup>();
        v.spacing = 6; v.childForceExpandHeight = false; v.childForceExpandWidth = true;
        v.childControlHeight = true; v.childControlWidth = true;
        content.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        sr.viewport = vr; sr.content = cr; sr.horizontal = false; sr.vertical = true;
        sr.scrollSensitivity = 30;
        sr.movementType = ScrollRect.MovementType.Clamped;
        if (id != null)
        {
            _scrollViews[id] = cr;
            if (_scrollY.TryGetValue(id, out var y)) cr.anchoredPosition = new Vector2(cr.anchoredPosition.x, y);
        }
        return content.transform;
    }
}
